using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Silk.NET.Core.Contexts;
using Silk.NET.Core.Loader;
using StardewModdingAPI;
using StardewValley;
using Silk.NET.OpenXR;
using Silk.NET.Core.Native;
using VkInstance = Silk.NET.Vulkan.Instance;
using VkPhysicalDevice = Silk.NET.Vulkan.PhysicalDevice;
using VkDevice = Silk.NET.Vulkan.Device;
using VkQueue = Silk.NET.Vulkan.Queue;
using XrInstance = Silk.NET.OpenXR.Instance;

namespace StardewVR
{
    public unsafe class VRRenderer : IDisposable
    {
        private readonly IMonitor monitor;
        private readonly ModConfig config;
        private readonly IModHelper helper;

        // OpenXR objects
        private XR xr;
        private XrInstance xrInstance;
        private ulong xrSystemId;
        private Session xrSession;
        private Space xrSpace;
        private Swapchain[] xrSwapchains = new Swapchain[2]; // Left and right eye
        private List<Silk.NET.Vulkan.Image>[] swapchainImages = new List<Silk.NET.Vulkan.Image>[2]; // Vulkan images for each swapchain

        // Vulkan objects
        private Silk.NET.Vulkan.Vk vk;
        private VkInstance vkInstance;
        private VkPhysicalDevice vkPhysicalDevice;
        private VkDevice vkDevice;
        private VkQueue vkQueue;
        
        private Silk.NET.Vulkan.CommandPool vkCommandPool;
        private Silk.NET.Vulkan.CommandBuffer vkCommandBuffer;
        
        // Staging buffer for copying game content to Vulkan
        private Silk.NET.Vulkan.Buffer vkStagingBuffer;
        private Silk.NET.Vulkan.DeviceMemory vkStagingMemory;
        private byte[] cpuImageData;
        private uint lastGameWidth = 0;
        private uint lastGameHeight = 0;

        private uint renderWidth = 1920;
        private uint renderHeight = 1080;

        public bool IsVRActive { get; private set; }
        private bool isInitialized = false;
        private int frameCount = 0;

        private SessionState sessionState = SessionState.Unknown;
        private bool sessionRunning = false;
        
        // VR head tracking
        private Posef currentHeadPose;
        private bool hasValidHeadPose = false;
        
        // 3D world representation
        private VRWorld3D world3D;
        private SoftwareRenderer softwareRenderer;
        private TilesheetLoader tilesheetLoader;
        
        // Rendering mode
        private bool render3DMode = true; // Set to true to test 3D rendering

        public VRRenderer(IMonitor monitor, ModConfig config, IModHelper helper)
        {
            this.monitor = monitor;
            this.config = config;
            this.helper = helper;
            this.world3D = new VRWorld3D(monitor);
            this.softwareRenderer = new SoftwareRenderer(monitor);
            this.tilesheetLoader = new TilesheetLoader(monitor, helper);
        }

        public bool Initialize()
        {
            this.monitor.Log("=== OPENXR + VULKAN (SILK.NET) ===", LogLevel.Info);
            
            // Check what graphics API Stardew Valley is using
            var graphicsDevice = Game1.graphics?.GraphicsDevice;
            if (graphicsDevice != null)
            {
                this.monitor.Log($"Stardew Valley GraphicsDevice: {graphicsDevice.GetType().Name}", LogLevel.Info);
                this.monitor.Log($"  Adapter: {graphicsDevice.Adapter?.Description}", LogLevel.Info);
            }

            try
            {
                // Initialize OpenXR
                if (!InitializeOpenXR())
                    return false;

                // Initialize Vulkan with OpenXR
                if (!InitializeVulkan())
                    return false;

                // Create OpenXR session
                if (!CreateSession())
                    return false;

                this.isInitialized = true;
                this.IsVRActive = true;

                this.monitor.Log("✓✓✓ OpenXR + Vulkan initialized! ✓✓✓", LogLevel.Info);
                this.monitor.Log("Put on your Quest and you should see rendering!", LogLevel.Info);
                return true;
            }
            catch (Exception ex)
            {
                this.monitor.Log($"Init error: {ex.Message}", LogLevel.Error);
                this.monitor.Log($"Stack: {ex.StackTrace}", LogLevel.Error);
                return false;
            }
        }

        private class StardewModPathResolver : DefaultPathResolver
        {
            public StardewModPathResolver(IModHelper helper)
            {
                Func<string, IEnumerable<string>> stardewModResolver = name =>
                {
                    return new[]
                    {
                        Path.Combine(helper.DirectoryPath, name)
                    };
                };
                Resolvers.Add(stardewModResolver);
            }
        }

        private XR GetApi()
        {
            var loader = LibraryLoader.GetPlatformDefaultLoader();
            return new XR(new DefaultNativeContext("openxr_loader.dll", loader, new StardewModPathResolver(helper)));
        }

        private bool InitializeOpenXR()
        {
            this.monitor.Log("Initializing OpenXR...", LogLevel.Info);

            xr = GetApi();

            // Create instance with Vulkan extension
            var appInfo = new ApplicationInfo
            {
                ApplicationVersion = 1,
                EngineVersion = 1,
                ApiVersion = 0x0001000000000000UL // XR version 1.0
            };

            // Copy strings into fixed buffers
            var appName = System.Text.Encoding.ASCII.GetBytes("StardewVR\0");
            var engineName = System.Text.Encoding.ASCII.GetBytes("StardewVR\0");

            for (int i = 0; i < Math.Min(appName.Length, 128); i++)
                appInfo.ApplicationName[i] = appName[i];

            for (int i = 0; i < Math.Min(engineName.Length, 128); i++)
                appInfo.EngineName[i] = engineName[i];

            // Enable Vulkan extension - use enable2 which has the better functions
            var extensionNames = new[]
            {
                Marshal.StringToHGlobalAnsi("XR_KHR_vulkan_enable2")
            };

            var extensionNamesPtr = Marshal.AllocHGlobal(IntPtr.Size * extensionNames.Length);
            for (int i = 0; i < extensionNames.Length; i++)
            {
                Marshal.WriteIntPtr(extensionNamesPtr, i * IntPtr.Size, extensionNames[i]);
            }

            var instanceCreateInfo = new InstanceCreateInfo
            {
                Type = StructureType.InstanceCreateInfo,
                ApplicationInfo = appInfo,
                EnabledExtensionCount = (uint)extensionNames.Length,
                EnabledExtensionNames = (byte**)extensionNamesPtr,
                EnabledApiLayerCount = 0
            };

            Result result = xr.CreateInstance(in instanceCreateInfo, ref xrInstance);

            // Cleanup
            for (int i = 0; i < extensionNames.Length; i++)
                Marshal.FreeHGlobal(extensionNames[i]);
            Marshal.FreeHGlobal(extensionNamesPtr);

            if (result != Result.Success)
            {
                this.monitor.Log($"OpenXR instance creation failed: {result}", LogLevel.Error);
                return false;
            }

            this.monitor.Log("✓ OpenXR instance created with Vulkan extension", LogLevel.Info);

            // Get system
            var systemGetInfo = new SystemGetInfo
            {
                Type = StructureType.SystemGetInfo,
                FormFactor = FormFactor.HeadMountedDisplay
            };

            result = xr.GetSystem(xrInstance, in systemGetInfo, ref xrSystemId);

            if (result != Result.Success)
            {
                this.monitor.Log($"Failed to get XR system: {result}", LogLevel.Error);
                return false;
            }

            // Get system properties
            var systemProperties = new SystemProperties
            {
                Type = StructureType.SystemProperties
            };

            xr.GetSystemProperties(xrInstance, xrSystemId, ref systemProperties);

            string systemName = Marshal.PtrToStringAnsi((IntPtr)systemProperties.SystemName);
            this.monitor.Log($"✓ XR System: {systemName}", LogLevel.Info);

            // Get recommended view configuration
            uint viewCount = 0;
            xr.EnumerateViewConfigurationView(xrInstance, xrSystemId, ViewConfigurationType.PrimaryStereo, 0, &viewCount, null);

            var views = stackalloc ViewConfigurationView[(int)viewCount];
            for (int i = 0; i < viewCount; i++)
            {
                views[i].Type = StructureType.ViewConfigurationView;
            }

            xr.EnumerateViewConfigurationView(xrInstance, xrSystemId, ViewConfigurationType.PrimaryStereo, viewCount, &viewCount, views);

            renderWidth = views[0].RecommendedImageRectWidth;
            renderHeight = views[0].RecommendedImageRectHeight;

            this.monitor.Log($"✓ Render size: {renderWidth}x{renderHeight}", LogLevel.Info);
            return true;
        }

        private bool InitializeVulkan()
        {
            this.monitor.Log("Initializing Vulkan for OpenXR...", LogLevel.Info);

            vk = Silk.NET.Vulkan.Vk.GetApi();

            // We need to get the actual vkGetInstanceProcAddr function pointer
            // The Silk.NET Vk context should have it
            IntPtr vkGetInstanceProcAddrPtr = IntPtr.Zero;
            
            // Try to get it from the Vulkan loader DLL directly
            try
            {
                // Load vulkan-1.dll
                IntPtr vulkanModule = NativeLibrary.Load("vulkan-1.dll");
                vkGetInstanceProcAddrPtr = NativeLibrary.GetExport(vulkanModule, "vkGetInstanceProcAddr");
                this.monitor.Log($"✓ Got vkGetInstanceProcAddr: {vkGetInstanceProcAddrPtr}", LogLevel.Info);
            }
            catch (Exception ex)
            {
                this.monitor.Log($"Failed to load vkGetInstanceProcAddr: {ex.Message}", LogLevel.Error);
                return false;
            }

            // Get xrCreateVulkanInstanceKHR function (from enable2 extension)
            Silk.NET.Core.PfnVoidFunction createInstanceFunc = default;
            IntPtr createInstanceName = Marshal.StringToHGlobalAnsi("xrCreateVulkanInstanceKHR");
            Result xrResult = xr.GetInstanceProcAddr(xrInstance, (byte*)createInstanceName, &createInstanceFunc);
            Marshal.FreeHGlobal(createInstanceName);

            if (xrResult != Result.Success || createInstanceFunc.Handle == null)
            {
                this.monitor.Log($"Failed to get xrCreateVulkanInstanceKHR: {xrResult}", LogLevel.Error);
                return false;
            }

            // Prepare Vulkan instance create info
            IntPtr vkAppNamePtr = Marshal.StringToHGlobalAnsi("StardewVR");
            IntPtr vkEngineNamePtr = Marshal.StringToHGlobalAnsi("StardewVR");

            var vkAppInfo = new Silk.NET.Vulkan.ApplicationInfo
            {
                SType = Silk.NET.Vulkan.StructureType.ApplicationInfo,
                PApplicationName = (byte*)vkAppNamePtr,
                ApplicationVersion = Silk.NET.Vulkan.Vk.MakeVersion(1, 0, 0),
                PEngineName = (byte*)vkEngineNamePtr,
                EngineVersion = Silk.NET.Vulkan.Vk.MakeVersion(1, 0, 0),
                ApiVersion = Silk.NET.Vulkan.Vk.Version12
            };

            var vkInstanceCreateInfo = new Silk.NET.Vulkan.InstanceCreateInfo
            {
                SType = Silk.NET.Vulkan.StructureType.InstanceCreateInfo,
                PApplicationInfo = &vkAppInfo
            };

            // Call xrCreateVulkanInstanceKHR
            // Convert IntPtr to PfnVoidFunction by reinterpreting the bytes
            Silk.NET.Core.PfnVoidFunction pfnGetInstanceProcAddr = default;
            *(IntPtr*)&pfnGetInstanceProcAddr = vkGetInstanceProcAddrPtr;
            
            var createInfo = new VulkanInstanceCreateInfoKHR
            {
                Type = StructureType.VulkanInstanceCreateInfoKhr,
                SystemId = xrSystemId,
                CreateFlags = 0,
                PfnGetInstanceProcAddr = pfnGetInstanceProcAddr,
                VulkanCreateInfo = &vkInstanceCreateInfo
            };

            Silk.NET.Vulkan.Instance vkInstanceResult = default;
            Silk.NET.Vulkan.Result vkCreateResult = default;

            delegate* unmanaged<XrInstance, VulkanInstanceCreateInfoKHR*, Silk.NET.Vulkan.Instance*, Silk.NET.Vulkan.Result*, int> createVkInstance =
                (delegate* unmanaged<XrInstance, VulkanInstanceCreateInfoKHR*, Silk.NET.Vulkan.Instance*, Silk.NET.Vulkan.Result*, int>)createInstanceFunc.Handle;

            int callResult = createVkInstance(xrInstance, &createInfo, &vkInstanceResult, &vkCreateResult);

            Marshal.FreeHGlobal(vkAppNamePtr);
            Marshal.FreeHGlobal(vkEngineNamePtr);

            if (callResult != 0 || vkCreateResult != Silk.NET.Vulkan.Result.Success)
            {
                this.monitor.Log($"xrCreateVulkanInstanceKHR failed: XR={callResult}, VK={vkCreateResult}", LogLevel.Error);
                this.monitor.Log($"  XR error code: {callResult} (0 = success, negative = error)", LogLevel.Error);
                this.monitor.Log($"  VK result: {vkCreateResult}", LogLevel.Error);
                this.monitor.Log($"  SystemId: {xrSystemId}", LogLevel.Error);
                return false;
            }

            vkInstance = vkInstanceResult;
            this.monitor.Log("✓ Vulkan instance created via OpenXR", LogLevel.Info);

            // Get xrGetVulkanGraphicsDevice2KHR function
            Silk.NET.Core.PfnVoidFunction getDeviceFunc = default;
            IntPtr getDeviceName = Marshal.StringToHGlobalAnsi("xrGetVulkanGraphicsDevice2KHR");
            xrResult = xr.GetInstanceProcAddr(xrInstance, (byte*)getDeviceName, &getDeviceFunc);
            Marshal.FreeHGlobal(getDeviceName);

            if (xrResult != Result.Success || getDeviceFunc.Handle == null)
            {
                this.monitor.Log($"Failed to get xrGetVulkanGraphicsDevice2KHR: {xrResult}", LogLevel.Error);
                return false;
            }

            // Get physical device from OpenXR
            var getDeviceInfo = new VulkanGraphicsDeviceGetInfoKHR
            {
                Type = StructureType.VulkanGraphicsDeviceGetInfoKhr,
                SystemId = xrSystemId,
                VulkanInstance = new Silk.NET.Core.Native.VkHandle(vkInstance.Handle)
            };

            Silk.NET.Vulkan.PhysicalDevice vkPhysicalDeviceResult = default;

            delegate* unmanaged<XrInstance, VulkanGraphicsDeviceGetInfoKHR*, Silk.NET.Vulkan.PhysicalDevice*, int> getVkDevice =
                (delegate* unmanaged<XrInstance, VulkanGraphicsDeviceGetInfoKHR*, Silk.NET.Vulkan.PhysicalDevice*, int>)getDeviceFunc.Handle;

            callResult = getVkDevice(xrInstance, &getDeviceInfo, &vkPhysicalDeviceResult);

            if (callResult != 0)
            {
                this.monitor.Log($"xrGetVulkanGraphicsDevice2KHR failed: {callResult}", LogLevel.Error);
                return false;
            }

            vkPhysicalDevice = vkPhysicalDeviceResult;

            Silk.NET.Vulkan.PhysicalDeviceProperties props;
            vk.GetPhysicalDeviceProperties(vkPhysicalDevice, out props);
            string deviceName = Marshal.PtrToStringAnsi((IntPtr)props.DeviceName);

            this.monitor.Log($"✓ Vulkan GPU from OpenXR: {deviceName}", LogLevel.Info);

            // Get xrCreateVulkanDeviceKHR function
            Silk.NET.Core.PfnVoidFunction createDeviceFunc = default;
            IntPtr createDeviceName = Marshal.StringToHGlobalAnsi("xrCreateVulkanDeviceKHR");
            xrResult = xr.GetInstanceProcAddr(xrInstance, (byte*)createDeviceName, &createDeviceFunc);
            Marshal.FreeHGlobal(createDeviceName);

            if (xrResult != Result.Success || createDeviceFunc.Handle == null)
            {
                this.monitor.Log($"Failed to get xrCreateVulkanDeviceKHR: {xrResult}", LogLevel.Error);
                return false;
            }

            // Create logical device via OpenXR
            var queueCreateInfo = new Silk.NET.Vulkan.DeviceQueueCreateInfo
            {
                SType = Silk.NET.Vulkan.StructureType.DeviceQueueCreateInfo,
                QueueFamilyIndex = 0,
                QueueCount = 1
            };

            float queuePriority = 1.0f;
            queueCreateInfo.PQueuePriorities = &queuePriority;

            var deviceCreateInfo = new Silk.NET.Vulkan.DeviceCreateInfo
            {
                SType = Silk.NET.Vulkan.StructureType.DeviceCreateInfo,
                QueueCreateInfoCount = 1,
                PQueueCreateInfos = &queueCreateInfo
            };

            var createDeviceInfo = new VulkanDeviceCreateInfoKHR
            {
                Type = StructureType.VulkanDeviceCreateInfoKhr,
                SystemId = xrSystemId,
                CreateFlags = 0,
                PfnGetInstanceProcAddr = pfnGetInstanceProcAddr,
                VulkanPhysicalDevice = new Silk.NET.Core.Native.VkHandle(vkPhysicalDevice.Handle),
                VulkanCreateInfo = &deviceCreateInfo
            };

            Silk.NET.Vulkan.Device vkDeviceResult = default;
            Silk.NET.Vulkan.Result vkDeviceCreateResult = default;

            delegate* unmanaged<XrInstance, VulkanDeviceCreateInfoKHR*, Silk.NET.Vulkan.Device*, Silk.NET.Vulkan.Result*, int> createVkDevice =
                (delegate* unmanaged<XrInstance, VulkanDeviceCreateInfoKHR*, Silk.NET.Vulkan.Device*, Silk.NET.Vulkan.Result*, int>)createDeviceFunc.Handle;

            callResult = createVkDevice(xrInstance, &createDeviceInfo, &vkDeviceResult, &vkDeviceCreateResult);

            if (callResult != 0 || vkDeviceCreateResult != Silk.NET.Vulkan.Result.Success)
            {
                this.monitor.Log($"xrCreateVulkanDeviceKHR failed: XR={callResult}, VK={vkDeviceCreateResult}", LogLevel.Error);
                return false;
            }

            vkDevice = vkDeviceResult;
            this.monitor.Log("✓ Vulkan device created via OpenXR", LogLevel.Info);

            // Get queue
            vk.GetDeviceQueue(vkDevice, 0, 0, out vkQueue);

            this.monitor.Log("✓ Vulkan device created via OpenXR", LogLevel.Info);
            
            // Create command pool
            var commandPoolCreateInfo = new Silk.NET.Vulkan.CommandPoolCreateInfo
            {
                SType = Silk.NET.Vulkan.StructureType.CommandPoolCreateInfo,
                QueueFamilyIndex = 0,
                Flags = Silk.NET.Vulkan.CommandPoolCreateFlags.ResetCommandBufferBit
            };
            
            Silk.NET.Vulkan.Result vkRes = vk.CreateCommandPool(vkDevice, in commandPoolCreateInfo, null, out vkCommandPool);
            if (vkRes != Silk.NET.Vulkan.Result.Success)
            {
                this.monitor.Log($"Failed to create command pool: {vkRes}", LogLevel.Error);
                return false;
            }
            
            // Allocate command buffer
            var commandBufferAllocateInfo = new Silk.NET.Vulkan.CommandBufferAllocateInfo
            {
                SType = Silk.NET.Vulkan.StructureType.CommandBufferAllocateInfo,
                CommandPool = vkCommandPool,
                Level = Silk.NET.Vulkan.CommandBufferLevel.Primary,
                CommandBufferCount = 1
            };
            
            vkRes = vk.AllocateCommandBuffers(vkDevice, in commandBufferAllocateInfo, out vkCommandBuffer);
            if (vkRes != Silk.NET.Vulkan.Result.Success)
            {
                this.monitor.Log($"Failed to allocate command buffer: {vkRes}", LogLevel.Error);
                return false;
            }
            
            this.monitor.Log("✓ Vulkan command pool and buffer created", LogLevel.Info);

            return true;
        }

        private bool CreateSession()
        {
            this.monitor.Log("Creating OpenXR session...", LogLevel.Info);

            // IMPORTANT: Get Vulkan graphics requirements BEFORE creating session
            var graphicsRequirements = new GraphicsRequirementsVulkanKHR
            {
                Type = StructureType.GraphicsRequirementsVulkanKhr
            };

            // Get the function pointer for xrGetVulkanGraphicsRequirements2KHR (enable2 version)
            Silk.NET.Core.PfnVoidFunction funcPtr = default;
            IntPtr namePtr = Marshal.StringToHGlobalAnsi("xrGetVulkanGraphicsRequirements2KHR");
            Result result = xr.GetInstanceProcAddr(xrInstance, (byte*)namePtr, &funcPtr);
            Marshal.FreeHGlobal(namePtr);

            if (result != Result.Success || funcPtr.Handle == null)
            {
                this.monitor.Log($"Failed to get xrGetVulkanGraphicsRequirements2KHR: {result}", LogLevel.Error);
                return false;
            }

            // Call the function
            delegate* unmanaged<XrInstance, ulong, GraphicsRequirementsVulkanKHR*, int> getVulkanRequirements =
                (delegate* unmanaged<XrInstance, ulong, GraphicsRequirementsVulkanKHR*, int>)funcPtr.Handle;

            int callResult = getVulkanRequirements(xrInstance, xrSystemId, &graphicsRequirements);

            if (callResult != 0)
            {
                this.monitor.Log($"GetVulkanGraphicsRequirements failed: {callResult}", LogLevel.Error);
                return false;
            }

            this.monitor.Log($"✓ Vulkan requirements obtained", LogLevel.Info);
            this.monitor.Log($"  Min API version: {graphicsRequirements.MinApiVersionSupported}", LogLevel.Info);
            this.monitor.Log($"  Max API version: {graphicsRequirements.MaxApiVersionSupported}", LogLevel.Info);

            // Create session with Vulkan binding
            var graphicsBinding = new GraphicsBindingVulkanKHR
            {
                Type = StructureType.GraphicsBindingVulkanKhr,
                Instance = new Silk.NET.Core.Native.VkHandle(vkInstance.Handle),
                PhysicalDevice = new Silk.NET.Core.Native.VkHandle(vkPhysicalDevice.Handle),
                Device = new Silk.NET.Core.Native.VkHandle(vkDevice.Handle),
                QueueFamilyIndex = 0,
                QueueIndex = 0
            };

            var sessionCreateInfo = new SessionCreateInfo
            {
                Type = StructureType.SessionCreateInfo,
                Next = &graphicsBinding,
                SystemId = xrSystemId
            };

            result = xr.CreateSession(xrInstance, in sessionCreateInfo, ref xrSession);

            if (result != Result.Success)
            {
                this.monitor.Log($"Session creation failed: {result}", LogLevel.Error);
                return false;
            }

            this.monitor.Log("✓ OpenXR session created", LogLevel.Info);

            // Create reference space
            var spaceCreateInfo = new ReferenceSpaceCreateInfo
            {
                Type = StructureType.ReferenceSpaceCreateInfo,
                ReferenceSpaceType = ReferenceSpaceType.Local,
                PoseInReferenceSpace = new Posef
                {
                    Orientation = new Quaternionf { X = 0, Y = 0, Z = 0, W = 1 },
                    Position = new Vector3f { X = 0, Y = 0, Z = 0 }
                }
            };

            result = xr.CreateReferenceSpace(xrSession, in spaceCreateInfo, ref xrSpace);

            if (result != Result.Success)
            {
                this.monitor.Log($"Space creation failed: {result}", LogLevel.Error);
                return false;
            }

            this.monitor.Log("✓ Reference space created", LogLevel.Info);

            // DON'T call BeginSession here - wait for the Ready state
            // BeginSession will be called in UpdateTracking when state changes to Ready
            
            // Create swapchains for rendering
            if (!CreateSwapchains())
                return false;

            // Create staging buffer AFTER we know the final render resolution
            if (!CreateStagingBuffer())
                return false;

            this.monitor.Log("✓ Session initialized (waiting for Ready state)", LogLevel.Info);
            
            // Poll events once to check initial state
            this.monitor.Log($"Current session state before polling: {sessionState}", LogLevel.Info);
            UpdateTracking();
            this.monitor.Log($"Session state after polling: {sessionState}", LogLevel.Info);
            
            // If we're already at Ready state, begin the session now
            if (sessionState == SessionState.Ready && !sessionRunning)
            {
                this.monitor.Log("Attempting to begin session...", LogLevel.Info);
                
                var sessionBeginInfo = new SessionBeginInfo
                {
                    Type = StructureType.SessionBeginInfo,
                    PrimaryViewConfigurationType = ViewConfigurationType.PrimaryStereo
                };

                result = xr.BeginSession(xrSession, in sessionBeginInfo);

                this.monitor.Log($"BeginSession result: {result}", LogLevel.Info);
                
                if (result == Result.Success)
                {
                    sessionRunning = true;
                    this.monitor.Log("✓ Session started immediately!", LogLevel.Info);
                }
                else
                {
                    this.monitor.Log($"BeginSession failed: {result}", LogLevel.Error);
                }
            }
            else
            {
                this.monitor.Log($"Not starting session: state={sessionState}, running={sessionRunning}", LogLevel.Info);
            }
            
            return true;
        }

        private bool CreateSwapchains()
        {
            this.monitor.Log("Creating swapchains...", LogLevel.Info);

            // Get the actual game resolution NOW (not during OpenXR init)
            var graphicsDevice = Game1.graphics?.GraphicsDevice;
            if (graphicsDevice != null)
            {
                renderWidth = (uint)graphicsDevice.Viewport.Width;
                renderHeight = (uint)graphicsDevice.Viewport.Height;
                this.monitor.Log($"Using game resolution for swapchains: {renderWidth}x{renderHeight}", LogLevel.Info);
            }
            else
            {
                this.monitor.Log($"WARNING: Game not ready, using default resolution: {renderWidth}x{renderHeight}", LogLevel.Warn);
            }

            // We need 2 swapchains (left and right eye)
            for (int eye = 0; eye < 2; eye++)
            {
                var swapchainCreateInfo = new SwapchainCreateInfo
                {
                    Type = StructureType.SwapchainCreateInfo,
                    UsageFlags = SwapchainUsageFlags.ColorAttachmentBit | SwapchainUsageFlags.TransferDstBit,
                    Format = 44, // VK_FORMAT_R8G8B8A8_SRGB
                    SampleCount = 1,
                    Width = renderWidth,
                    Height = renderHeight,
                    FaceCount = 1,
                    ArraySize = 1,
                    MipCount = 1
                };

                Result result = xr.CreateSwapchain(xrSession, in swapchainCreateInfo, ref xrSwapchains[eye]);

                if (result != Result.Success)
                {
                    this.monitor.Log($"Failed to create swapchain {eye}: {result}", LogLevel.Error);
                    return false;
                }

                this.monitor.Log($"✓ Swapchain {eye} created", LogLevel.Info);

                // Enumerate swapchain images
                uint imageCount = 0;
                result = xr.EnumerateSwapchainImages(xrSwapchains[eye], 0, &imageCount, null);
                
                if (result != Result.Success)
                {
                    this.monitor.Log($"Failed to get swapchain image count: {result}", LogLevel.Error);
                    return false;
                }

                this.monitor.Log($"  Swapchain {eye} has {imageCount} images", LogLevel.Info);

                // Get the actual Vulkan images
                var swapchainVkImages = stackalloc SwapchainImageVulkanKHR[(int)imageCount];
                for (int i = 0; i < imageCount; i++)
                {
                    swapchainVkImages[i].Type = StructureType.SwapchainImageVulkanKhr;
                }

                result = xr.EnumerateSwapchainImages(xrSwapchains[eye], imageCount, &imageCount, (SwapchainImageBaseHeader*)swapchainVkImages);

                if (result != Result.Success)
                {
                    this.monitor.Log($"Failed to enumerate swapchain images: {result}", LogLevel.Error);
                    return false;
                }

                // Store the images
                swapchainImages[eye] = new List<Silk.NET.Vulkan.Image>();
                for (int i = 0; i < imageCount; i++)
                {
                    var vkImage = new Silk.NET.Vulkan.Image(swapchainVkImages[i].Image);
                    swapchainImages[eye].Add(vkImage);
                    this.monitor.Log($"  Image {i}: Handle={vkImage.Handle}", LogLevel.Info);
                }
            }

            return true;
        }

        private bool CreateStagingBuffer()
        {
            this.monitor.Log("Creating staging buffer...", LogLevel.Info);
            
            // Create staging buffer for game content transfer
            ulong stagingBufferSize = renderWidth * renderHeight * 4; // RGBA8
            
            var bufferCreateInfo = new Silk.NET.Vulkan.BufferCreateInfo
            {
                SType = Silk.NET.Vulkan.StructureType.BufferCreateInfo,
                Size = stagingBufferSize,
                Usage = Silk.NET.Vulkan.BufferUsageFlags.TransferSrcBit,
                SharingMode = Silk.NET.Vulkan.SharingMode.Exclusive
            };
            
            Silk.NET.Vulkan.Result vkRes = vk.CreateBuffer(vkDevice, in bufferCreateInfo, null, out vkStagingBuffer);
            if (vkRes != Silk.NET.Vulkan.Result.Success)
            {
                this.monitor.Log($"Failed to create staging buffer: {vkRes}", LogLevel.Error);
                return false;
            }
            
            // Get memory requirements
            Silk.NET.Vulkan.MemoryRequirements memReqs;
            vk.GetBufferMemoryRequirements(vkDevice, vkStagingBuffer, out memReqs);
            
            // Find host-visible memory type
            Silk.NET.Vulkan.PhysicalDeviceMemoryProperties memProps;
            vk.GetPhysicalDeviceMemoryProperties(vkPhysicalDevice, out memProps);
            
            uint memoryTypeIndex = 0;
            bool foundMemoryType = false;
            for (uint i = 0; i < memProps.MemoryTypeCount; i++)
            {
                if ((memReqs.MemoryTypeBits & (1 << (int)i)) != 0 &&
                    (memProps.MemoryTypes[(int)i].PropertyFlags & 
                     (Silk.NET.Vulkan.MemoryPropertyFlags.HostVisibleBit | 
                      Silk.NET.Vulkan.MemoryPropertyFlags.HostCoherentBit)) ==
                     (Silk.NET.Vulkan.MemoryPropertyFlags.HostVisibleBit | 
                      Silk.NET.Vulkan.MemoryPropertyFlags.HostCoherentBit))
                {
                    memoryTypeIndex = i;
                    foundMemoryType = true;
                    break;
                }
            }
            
            if (!foundMemoryType)
            {
                this.monitor.Log("Failed to find suitable memory type", LogLevel.Error);
                return false;
            }
            
            // Allocate memory
            var allocInfo = new Silk.NET.Vulkan.MemoryAllocateInfo
            {
                SType = Silk.NET.Vulkan.StructureType.MemoryAllocateInfo,
                AllocationSize = memReqs.Size,
                MemoryTypeIndex = memoryTypeIndex
            };
            
            vkRes = vk.AllocateMemory(vkDevice, in allocInfo, null, out vkStagingMemory);
            if (vkRes != Silk.NET.Vulkan.Result.Success)
            {
                this.monitor.Log($"Failed to allocate staging memory: {vkRes}", LogLevel.Error);
                return false;
            }
            
            vk.BindBufferMemory(vkDevice, vkStagingBuffer, vkStagingMemory, 0);
            
            cpuImageData = new byte[stagingBufferSize];
            this.monitor.Log($"✓ Staging buffer created: {renderWidth}x{renderHeight} = {stagingBufferSize} bytes", LogLevel.Info);
            
            return true;
        }

        public void UpdateTracking()
        {
            if (!IsVRActive || !isInitialized) return;

            // Poll events
            var eventData = new EventDataBuffer
            {
                Type = StructureType.EventDataBuffer
            };

            while (xr.PollEvent(xrInstance, &eventData) == Result.Success) {
                if (eventData.Type == StructureType.EventDataSessionStateChanged)
                {
                    var stateEvent = (EventDataSessionStateChanged*)&eventData;
                    var oldState = sessionState;
                    sessionState = stateEvent->State;

                    this.monitor.Log($"Session state: {oldState} -> {sessionState}", LogLevel.Info);
                }
            }

            // Check if we need to start the session (whether from event or just checking)
            if (sessionState == SessionState.Ready && !sessionRunning)
            {
                this.monitor.Log("Session is Ready, starting session...", LogLevel.Info);
                
                var sessionBeginInfo = new SessionBeginInfo
                {
                    Type = StructureType.SessionBeginInfo,
                    PrimaryViewConfigurationType = ViewConfigurationType.PrimaryStereo
                };

                Result result = xr.BeginSession(xrSession, in sessionBeginInfo);

                if (result == Result.Success)
                {
                    sessionRunning = true;
                    this.monitor.Log("✓ Session started!", LogLevel.Info);
                }
                else
                {
                    this.monitor.Log($"BeginSession failed: {result}", LogLevel.Error);
                }
            }
            else if (sessionState == SessionState.Stopping && sessionRunning)
            {
                // End the session when it's stopping
                xr.EndSession(xrSession);
                sessionRunning = false;
                this.monitor.Log("Session ended - VR mode closed", LogLevel.Info);
            }
            else if (sessionState == SessionState.Exiting)
            {
                // User has quit VR - exit the game
                this.monitor.Log("VR session exiting - closing game...", LogLevel.Info);
                Game1.quit = true;
            }
            else if (sessionState == SessionState.LossPending)
            {
                // VR connection lost
                this.monitor.Log("VR session loss pending - closing game...", LogLevel.Warn);
                Game1.quit = true;
            }
        }

        public void RenderWorldVR(SpriteBatch spriteBatch) { }
        
        public void ExploreCurrentMap()
        {
            var location = Game1.currentLocation;
            if (location == null)
            {
                this.monitor.Log("No current location!", LogLevel.Warn);
                return;
            }

            this.monitor.Log($"=== EXPLORING MAP: {location.Name} ===", LogLevel.Info);
            this.monitor.Log($"Map size: {location.Map.DisplayWidth}x{location.Map.DisplayHeight} pixels", LogLevel.Info);
            this.monitor.Log($"Tiles per tile: 64x64 pixels (standard)", LogLevel.Info);
            
            // Get layers
            this.monitor.Log($"Total layers: {location.Map.Layers.Count}", LogLevel.Info);
            foreach (var layer in location.Map.Layers)
            {
                this.monitor.Log($"  - Layer '{layer.Id}': {layer.LayerWidth}x{layer.LayerHeight} tiles", LogLevel.Info);
            }

            // Get player position
            var playerPos = Game1.player.Position;
            var playerTile = new Microsoft.Xna.Framework.Point((int)(playerPos.X / 64), (int)(playerPos.Y / 64));
            this.monitor.Log($"Player tile position: ({playerTile.X}, {playerTile.Y})", LogLevel.Info);
            
            // Sample tiles around player (5x5 area)
            this.monitor.Log("Sampling 5x5 area around player:", LogLevel.Info);
            
            var backLayer = location.Map.GetLayer("Back");
            var buildingsLayer = location.Map.GetLayer("Buildings");
            var frontLayer = location.Map.GetLayer("Front");
            
            for (int dy = -2; dy <= 2; dy++)
            {
                for (int dx = -2; dx <= 2; dx++)
                {
                    int x = playerTile.X + dx;
                    int y = playerTile.Y + dy;
                    
                    if (x < 0 || y < 0 || x >= backLayer.LayerWidth || y >= backLayer.LayerHeight)
                        continue;
                    
                    var backTile = backLayer?.Tiles[x, y];
                    var buildingTile = buildingsLayer?.Tiles[x, y];
                    var frontTile = frontLayer?.Tiles[x, y];
                    
                    if (dx == 0 && dy == 0)
                    {
                        this.monitor.Log($"  [{x},{y}] (PLAYER):", LogLevel.Info);
                    }
                    else if (backTile != null || buildingTile != null || frontTile != null)
                    {
                        this.monitor.Log($"  [{x},{y}]:", LogLevel.Info);
                    }
                    else
                    {
                        continue;
                    }
                    
                    if (backTile != null)
                    {
                        this.monitor.Log($"    Back: TileIndex={backTile.TileIndex}, Sheet={backTile.TileSheet?.Id ?? "null"}", LogLevel.Info);
                    }
                    
                    if (buildingTile != null)
                    {
                        this.monitor.Log($"    Buildings: TileIndex={buildingTile.TileIndex}, Sheet={buildingTile.TileSheet?.Id ?? "null"}", LogLevel.Info);
                    }
                    
                    if (frontTile != null)
                    {
                        this.monitor.Log($"    Front: TileIndex={frontTile.TileIndex}, Sheet={frontTile.TileSheet?.Id ?? "null"}", LogLevel.Info);
                    }
                }
            }
            
            // List available tilesheets
            this.monitor.Log("Available tilesheets:", LogLevel.Info);
            foreach (var tilesheet in location.Map.TileSheets)
            {
                this.monitor.Log($"  - '{tilesheet.Id}': {tilesheet.ImageSource}, {tilesheet.SheetWidth}x{tilesheet.SheetHeight} pixels, {tilesheet.TileCount} tiles total", LogLevel.Info);
            }

            this.monitor.Log("=== EXPLORATION COMPLETE ===", LogLevel.Info);
            
            // Now build the 3D world representation
            this.monitor.Log("Building 3D world...", LogLevel.Info);
            world3D.BuildSimple3DWorld();
        }
        
        /// <summary>
        /// Render 3D world for a specific eye - using FIXED camera, OpenXR handles head tracking
        /// </summary>
        private void Render3DWorldForEye(int eye)
        {
            // Initialize software renderer with our pixel buffer
            softwareRenderer.Initialize((int)renderWidth, (int)renderHeight, cpuImageData);
            
            // Clear to sky blue
            softwareRenderer.Clear(135, 206, 235);
            
            // Use head-tracked first-person camera
            var playerPosVec = Game1.player.Position;
            
            // For the quad layer: render bird's eye view looking down
            // The quad will be positioned horizontally at player's feet
            Vector3 cameraPos = new Vector3(
                (playerPosVec.X / 64.0f) * 0.64f,
                5.0f,  // Above
                -(playerPosVec.Y / 64.0f) * 0.64f
            );
            
            // Look straight down
            Vector3 lookAt = new Vector3(
                (playerPosVec.X / 64.0f) * 0.64f,
                0.0f,
                -(playerPosVec.Y / 64.0f) * 0.64f
            );
            
            softwareRenderer.SetCamera(cameraPos, lookAt);
            
            // Render each floor tile WITH TEXTURES
            int tilesRendered = 0;
            var location = Game1.currentLocation;
            if (location != null)
            {
                var backLayer = location.Map.GetLayer("Back");
                var playerPos = Game1.player.Position;
                var playerTile = new Microsoft.Xna.Framework.Point((int)(playerPos.X / 64), (int)(playerPos.Y / 64));
                
                // Render 20x20 area (10 tiles in each direction)
                int radius = 10;
                for (int dy = -radius; dy <= radius; dy++)
                {
                    for (int dx = -radius; dx <= radius; dx++)
                    {
                        int tileX = playerTile.X + dx;
                        int tileY = playerTile.Y + dy;
                        
                        if (tileX >= 0 && tileY >= 0 && tileX < backLayer.LayerWidth && tileY < backLayer.LayerHeight)
                        {
                            var tile = backLayer.Tiles[tileX, tileY];
                            if (tile != null)
                            {
                                Vector3 worldPos = new Vector3(tileX * 0.64f, 0.0f, -tileY * 0.64f);
                                
                                // Get the correct tilesheet path from ImageSource
                                string tilesheetPath = tile.TileSheet.ImageSource;
                                
                                // Get tile size - might need to calculate from sheet dimensions
                                int tileSheetTileWidth = 16; // Default for Stardew
                                int tileSheetTileHeight = 16;
                                
                                // Try to get from tilesheet properties
                                try
                                {
                                    // Access SheetWidth/SheetHeight which are the dimensions
                                    var sheetWidth = tile.TileSheet.SheetWidth;
                                    var sheetHeight = tile.TileSheet.SheetHeight;
                                    
                                    // Log edge tiles (positions near boundaries)
                                    bool isEdge = (dx == -radius || dx == radius || dy == -radius || dy == radius);
                                    if (tilesRendered < 5 || isEdge)
                                    {
                                        this.monitor.Log($"Tile at ({tileX},{tileY}) [offset {dx},{dy}]: Index={tile.TileIndex}, Sheet={tilesheetPath}", LogLevel.Info);
                                    }
                                    
                                    // For Stardew, tiles are typically 16x16
                                    tileSheetTileWidth = 16;
                                    tileSheetTileHeight = 16;
                                }
                                catch (Exception ex)
                                {
                                    this.monitor.Log($"Error reading tile size: {ex.Message}", LogLevel.Warn);
                                }
                                
                                // Load tilesheet if needed
                                tilesheetLoader.LoadTilesheet(tilesheetPath);
                                
                                // Get actual tile texture with correct tile size!
                                byte[] tileTexture = tilesheetLoader.GetTilePixels(tilesheetPath, tile.TileIndex, tileSheetTileWidth);
                                
                                if (tileTexture != null)
                                {
                                    // Render with real texture (use actual tile size)
                                    softwareRenderer.RenderFloorTileTextured(worldPos, 0.64f, tileTexture, tileSheetTileWidth);
                                }
                                else
                                {
                                    // Fallback to colored squares
                                    byte r = (byte)((tile.TileIndex * 37) % 200 + 55);
                                    byte g = (byte)((tile.TileIndex * 73) % 200 + 55);
                                    byte b = (byte)((tile.TileIndex * 151) % 200 + 55);
                                    softwareRenderer.RenderFloorTile(worldPos, 0.64f, r, g, b);
                                }
                                
                                tilesRendered++;
                            }
                        }
                    }
                }
            }
            
            if (frameCount % 120 == 0 && eye == 0)
            {
                int projectedCount = softwareRenderer.GetLastProjectedCount();
                int pixelsDrawn = softwareRenderer.GetTotalPixelsDrawn();
                string debugInfo = softwareRenderer.GetDebugInfo();
                
                this.monitor.Log($"Rendered {tilesRendered} tiles, {projectedCount} projected, {pixelsDrawn} pixels drawn", LogLevel.Info);
                this.monitor.Log($"First quad: {debugInfo}", LogLevel.Info);
            }
            
            // Don't apply roll correction - let VR compositor handle it naturally
            // Counter-rotating causes blur and discomfort
            // softwareRenderer.ApplyRollCorrection();
        }
        
        /// <summary>
        /// Render 3D world using software rasterization
        /// </summary>
        private void Render3DWorld()
        {
            // Initialize software renderer with our pixel buffer
            softwareRenderer.Initialize((int)renderWidth, (int)renderHeight, cpuImageData);
            
            // Clear to sky blue
            softwareRenderer.Clear(135, 206, 235);
            
            // Get camera transform with head tracking
            Vector3 cameraPos, lookAt;
            
            if (hasValidHeadPose)
            {
                // Convert OpenXR quaternion to yaw/pitch
                var quat = currentHeadPose.Orientation;
                
                // Convert quaternion to Euler angles
                // Yaw (Y-axis rotation)
                float yaw = (float)Math.Atan2(2.0f * (quat.W * quat.Y + quat.X * quat.Z),
                                              1.0f - 2.0f * (quat.Y * quat.Y + quat.X * quat.X));
                
                // Pitch (X-axis rotation)
                float sinp = 2.0f * (quat.W * quat.X - quat.Z * quat.Y);
                float pitch;
                if (Math.Abs(sinp) >= 1)
                    pitch = (float)Math.CopySign(Math.PI / 2, sinp); // Use 90 degrees if out of range
                else
                    pitch = (float)Math.Asin(sinp);
                
                // Roll (Z-axis rotation)
                float roll = (float)Math.Atan2(2.0f * (quat.W * quat.Z + quat.X * quat.Y),
                                               1.0f - 2.0f * (quat.X * quat.X + quat.Z * quat.Z));
                
                // Get first-person camera with head tracking
                (cameraPos, lookAt) = world3D.GetFirstPersonCameraTransform(yaw, pitch, roll);
                
                if (frameCount % 120 == 0)
                    this.monitor.Log($"First-person camera at ({cameraPos.X:F2}, {cameraPos.Y:F2}, {cameraPos.Z:F2}), yaw={yaw:F2}, pitch={pitch:F2}", LogLevel.Info);
            }
            else
            {
                // Fallback to bird's eye view
                (cameraPos, lookAt) = world3D.GetCameraTransform();
            }
            
            softwareRenderer.SetCamera(cameraPos, lookAt);
            
            // Render each floor tile
            var tiles = world3D.GetFloorVertices();
            int tileCount = tiles.Count / 6; // 6 vertices per tile (2 triangles)
            
            int tilesRendered = 0;
            if (frameCount % 120 == 0)
                this.monitor.Log($"Attempting to render up to {tileCount} tiles from camera at ({cameraPos.X:F2}, {cameraPos.Y:F2}, {cameraPos.Z:F2}) looking at ({lookAt.X:F2}, {lookAt.Y:F2}, {lookAt.Z:F2})", LogLevel.Info);
            
            // For now, just render colored rectangles for each tile
            // We'll use different colors to distinguish tiles
            var floorTiles = new System.Collections.Generic.List<VRWorld3D.FloorTile>();
            var location = Game1.currentLocation;
            if (location != null)
            {
                var backLayer = location.Map.GetLayer("Back");
                var playerPos = Game1.player.Position;
                var playerTile = new Microsoft.Xna.Framework.Point((int)(playerPos.X / 64), (int)(playerPos.Y / 64));
                
                // Render 20x20 area (10 tiles in each direction)
                int radius = 10;
                for (int dy = -radius; dy <= radius; dy++)
                {
                    for (int dx = -radius; dx <= radius; dx++)
                    {
                        int tileX = playerTile.X + dx;
                        int tileY = playerTile.Y + dy;
                        
                        if (tileX >= 0 && tileY >= 0 && tileX < backLayer.LayerWidth && tileY < backLayer.LayerHeight)
                        {
                            var tile = backLayer.Tiles[tileX, tileY];
                            if (tile != null)
                            {
                                Vector3 worldPos = new Vector3(tileX * 0.64f, 0.0f, -tileY * 0.64f);
                                
                                // Use different colors based on tile index for variety
                                byte r = (byte)((tile.TileIndex * 37) % 200 + 55);
                                byte g = (byte)((tile.TileIndex * 73) % 200 + 55);
                                byte b = (byte)((tile.TileIndex * 151) % 200 + 55);
                                
                                softwareRenderer.RenderFloorTile(worldPos, 0.64f, r, g, b);
                                tilesRendered++;
                            }
                        }
                    }
                }
            }
            
            if (frameCount % 120 == 0 && tilesRendered > 0)
                this.monitor.Log($"Successfully rendered {tilesRendered} tiles", LogLevel.Info);
        }
        
        /// <summary>
        /// Render a test pattern (gradient) instead of game content
        /// </summary>
        private void RenderTestPattern(int eye, uint imageIndex)
        {
            // Create a simple gradient pattern in CPU memory
            for (uint y = 0; y < renderHeight; y++)
            {
                for (uint x = 0; x < renderWidth; x++)
                {
                    int idx = (int)((y * renderWidth + x) * 4);
                    
                    if (idx + 3 < cpuImageData.Length)
                    {
                        // Create a gradient: Red increases left to right, Green increases top to bottom
                        cpuImageData[idx + 0] = (byte)((x * 255) / renderWidth);   // R
                        cpuImageData[idx + 1] = (byte)((y * 255) / renderHeight);  // G
                        cpuImageData[idx + 2] = (byte)(128);  // B - constant
                        cpuImageData[idx + 3] = 255;          // A - opaque
                    }
                }
            }
        }
        
        private bool CaptureGameFramebuffer()
        {
            try
            {
                var graphicsDevice = Game1.graphics?.GraphicsDevice;
                if (graphicsDevice == null) return false;
                
                // Get current viewport size
                uint width = (uint)graphicsDevice.Viewport.Width;
                uint height = (uint)graphicsDevice.Viewport.Height;
                
                // If game resolution changed, recreate everything
                if (width != lastGameWidth || height != lastGameHeight)
                {
                    this.monitor.Log($"Game resolution changed: {lastGameWidth}x{lastGameHeight} -> {width}x{height}", LogLevel.Info);
                    this.monitor.Log("Recreating swapchains and staging buffer...", LogLevel.Info);
                    
                    // Cleanup old resources
                    if (vkStagingBuffer.Handle != 0)
                    {
                        vk.DestroyBuffer(vkDevice, vkStagingBuffer, null);
                        vkStagingBuffer = default;
                    }
                    if (vkStagingMemory.Handle != 0)
                    {
                        vk.FreeMemory(vkDevice, vkStagingMemory, null);
                        vkStagingMemory = default;
                    }
                    
                    // Destroy old swapchains
                    for (int i = 0; i < xrSwapchains.Length; i++)
                    {
                        if (xrSwapchains[i].Handle != 0)
                        {
                            xr.DestroySwapchain(xrSwapchains[i]);
                            xrSwapchains[i] = default;
                        }
                    }
                    
                    // Update render size
                    renderWidth = width;
                    renderHeight = height;
                    lastGameWidth = width;
                    lastGameHeight = height;
                    
                    // Recreate swapchains with new size
                    if (!CreateSwapchains())
                    {
                        this.monitor.Log("Failed to recreate swapchains!", LogLevel.Error);
                        return false;
                    }
                    
                    // Recreate staging buffer with new size
                    if (!CreateStagingBuffer())
                    {
                        this.monitor.Log("Failed to recreate staging buffer!", LogLevel.Error);
                        return false;
                    }
                    
                    this.monitor.Log($"✓ Recreated resources for {width}x{height}", LogLevel.Info);
                }
                
                if (frameCount % 120 == 0)
                    this.monitor.Log($"Capturing: game={width}x{height}, render={renderWidth}x{renderHeight}, buffer={cpuImageData.Length} bytes", LogLevel.Info);
                
                // Create a Color array to hold the backbuffer data
                Color[] backbufferData = new Color[width * height];
                
                // Read the backbuffer
                graphicsDevice.GetBackBufferData(backbufferData);
                
                // Convert Color[] to byte[] (RGBA) and flip vertically
                for (int y = 0; y < height; y++)
                {
                    for (int x = 0; x < width; x++)
                    {
                        // Flip Y coordinate for Vulkan
                        int srcY = (int)height - 1 - y;
                        int srcIdx = srcY * (int)width + x;
                        int dstIdx = (y * (int)width + x) * 4;
                        
                        if (srcIdx >= backbufferData.Length || dstIdx + 3 >= cpuImageData.Length)
                        {
                            this.monitor.Log($"ERROR: Out of bounds! src={srcIdx}/{backbufferData.Length}, dst={dstIdx}/{cpuImageData.Length}", LogLevel.Error);
                            return false;
                        }
                        
                        // Swap R and B channels (BGR vs RGB difference)
                        cpuImageData[dstIdx + 0] = backbufferData[srcIdx].B;
                        cpuImageData[dstIdx + 1] = backbufferData[srcIdx].G;
                        cpuImageData[dstIdx + 2] = backbufferData[srcIdx].R;
                        cpuImageData[dstIdx + 3] = backbufferData[srcIdx].A;
                    }
                }
                
                return true;
            }
            catch (Exception ex)
            {
                this.monitor.Log($"Failed to capture framebuffer: {ex.Message}", LogLevel.Error);
                return false;
            }
        }

        public void ComposeVRFrame(SpriteBatch spriteBatch)
        {
            if (!IsVRActive || !isInitialized) return;

            frameCount++;

            // Always poll for state changes
            UpdateTracking();

            // Allow rendering if session is running (even if state is still Ready)
            if (!sessionRunning)
            {
                if (frameCount % 120 == 0)
                    this.monitor.Log($"Session not running yet: {sessionState}", LogLevel.Info);
                return;
            }

            try
            {
                // Wait for the next frame
                var frameWaitInfo = new FrameWaitInfo
                {
                    Type = StructureType.FrameWaitInfo
                };

                var frameState = new FrameState
                {
                    Type = StructureType.FrameState
                };

                Result result = xr.WaitFrame(xrSession, in frameWaitInfo, ref frameState);
                if (result != Result.Success)
                {
                    if (frameCount % 60 == 0)
                        this.monitor.Log($"WaitFrame failed: {result}", LogLevel.Warn);
                    return;
                }

                // Begin frame
                var frameBeginInfo = new FrameBeginInfo
                {
                    Type = StructureType.FrameBeginInfo
                };

                result = xr.BeginFrame(xrSession, in frameBeginInfo);
                if (result != Result.Success)
                {
                    if (frameCount % 60 == 0)
                        this.monitor.Log($"BeginFrame failed: {result}", LogLevel.Warn);
                    return;
                }

                // Only render if frame should be rendered
                uint layerCount = 0;
                CompositionLayerBaseHeader* layerPtr = null;
                
                if (frameCount % 120 == 0)
                    this.monitor.Log($"ShouldRender: {frameState.ShouldRender}", LogLevel.Info);
                
                if (frameState.ShouldRender > 0)
                {
                    // Locate views
                    var viewLocateInfo = new ViewLocateInfo
                    {
                        Type = StructureType.ViewLocateInfo,
                        ViewConfigurationType = ViewConfigurationType.PrimaryStereo,
                        DisplayTime = frameState.PredictedDisplayTime,
                        Space = xrSpace
                    };

                    var viewState = new ViewState
                    {
                        Type = StructureType.ViewState
                    };

                    uint viewCountOutput = 0;
                    var views = stackalloc View[2];
                    views[0].Type = StructureType.View;
                    views[1].Type = StructureType.View;

                    result = xr.LocateView(xrSession, in viewLocateInfo, ref viewState, 2, &viewCountOutput, views);
                    
                    if (frameCount % 120 == 0)
                    {
                        this.monitor.Log($"LocateViews result: {result}, viewCount: {viewCountOutput}", LogLevel.Info);
                        if (result == Result.Success && viewCountOutput > 0)
                        {
                            this.monitor.Log($"  Left Eye FOV: angleLeft={views[0].Fov.AngleLeft}, angleRight={views[0].Fov.AngleRight}, angleUp={views[0].Fov.AngleUp}, angleDown={views[0].Fov.AngleDown}", LogLevel.Info);
                            this.monitor.Log($"  Left Eye Pos: X={views[0].Pose.Position.X}, Y={views[0].Pose.Position.Y}, Z={views[0].Pose.Position.Z}", LogLevel.Info);
                        }
                    }
                    
                    // Store head pose for camera tracking (use left eye as reference)
                    if (result == Result.Success && viewCountOutput > 0)
                    {
                        currentHeadPose = views[0].Pose;
                        hasValidHeadPose = true;
                    }
                    
                    if (result == Result.Success)
                    {
                        // For quad layer: render ONCE (not per-eye)
                        if (render3DMode)
                        {
                            Render3DWorldForEye(0); // Render from eye 0 perspective
                        }
                        else
                        {
                            bool captureSuccess = CaptureGameFramebuffer();
                            if (!captureSuccess && frameCount % 60 == 0)
                            {
                                this.monitor.Log("Failed to capture framebuffer", LogLevel.Warn);
                            }
                        }
                        
                        // Only use first swapchain for quad layer
                        int eye = 0;
                        
                        // Acquire swapchain image
                        var acquireInfo = new SwapchainImageAcquireInfo
                        {
                            Type = StructureType.SwapchainImageAcquireInfo
                        };

                        uint imageIndex = 0;
                        result = xr.AcquireSwapchainImage(xrSwapchains[eye], in acquireInfo, &imageIndex);
                        
                        if (frameCount % 120 == 0)
                            this.monitor.Log($"AcquireSwapchainImage: {result}, index: {imageIndex}", LogLevel.Info);
                        
                        if (result == Result.Success)
                        {
                            // Wait for swapchain image
                            var waitInfo = new SwapchainImageWaitInfo
                            {
                                Type = StructureType.SwapchainImageWaitInfo,
                                Timeout = long.MaxValue
                            };

                            xr.WaitSwapchainImage(xrSwapchains[eye], in waitInfo);

                            // Render the content to the swapchain image!
                            var vkImage = swapchainImages[eye][(int)imageIndex];
                            
                            // Begin command buffer
                            var beginInfo = new Silk.NET.Vulkan.CommandBufferBeginInfo
                            {
                                SType = Silk.NET.Vulkan.StructureType.CommandBufferBeginInfo,
                                Flags = Silk.NET.Vulkan.CommandBufferUsageFlags.OneTimeSubmitBit
                            };
                            
                            vk.BeginCommandBuffer(vkCommandBuffer, in beginInfo);
                            
                            // Upload game data to staging buffer
                            void* mappedMemory;
                            vk.MapMemory(vkDevice, vkStagingMemory, 0, (ulong)cpuImageData.Length, 0, &mappedMemory);
                            fixed (byte* dataPtr = cpuImageData)
                            {
                                Buffer.MemoryCopy(dataPtr, mappedMemory, cpuImageData.Length, cpuImageData.Length);
                            }
                            vk.UnmapMemory(vkDevice, vkStagingMemory);
                            
                            // Transition image to TRANSFER_DST
                            var barrier = new Silk.NET.Vulkan.ImageMemoryBarrier
                            {
                                SType = Silk.NET.Vulkan.StructureType.ImageMemoryBarrier,
                                SrcAccessMask = 0,
                                DstAccessMask = Silk.NET.Vulkan.AccessFlags.TransferWriteBit,
                                OldLayout = Silk.NET.Vulkan.ImageLayout.Undefined,
                                NewLayout = Silk.NET.Vulkan.ImageLayout.TransferDstOptimal,
                                SrcQueueFamilyIndex = Silk.NET.Vulkan.Vk.QueueFamilyIgnored,
                                DstQueueFamilyIndex = Silk.NET.Vulkan.Vk.QueueFamilyIgnored,
                                Image = vkImage,
                                SubresourceRange = new Silk.NET.Vulkan.ImageSubresourceRange
                                {
                                    AspectMask = Silk.NET.Vulkan.ImageAspectFlags.ColorBit,
                                    BaseMipLevel = 0,
                                    LevelCount = 1,
                                    BaseArrayLayer = 0,
                                    LayerCount = 1
                                }
                            };
                            
                            vk.CmdPipelineBarrier(
                                vkCommandBuffer,
                                Silk.NET.Vulkan.PipelineStageFlags.TopOfPipeBit,
                                Silk.NET.Vulkan.PipelineStageFlags.TransferBit,
                                0, 0, null, 0, null, 1, &barrier
                            );
                            
                            // Copy from staging buffer to image (same for both eyes)
                            var bufferImageCopy = new Silk.NET.Vulkan.BufferImageCopy
                            {
                                BufferOffset = 0,
                                BufferRowLength = renderWidth,
                                BufferImageHeight = renderHeight,
                                ImageSubresource = new Silk.NET.Vulkan.ImageSubresourceLayers
                                {
                                    AspectMask = Silk.NET.Vulkan.ImageAspectFlags.ColorBit,
                                    MipLevel = 0,
                                    BaseArrayLayer = 0,
                                    LayerCount = 1
                                },
                                ImageOffset = new Silk.NET.Vulkan.Offset3D { X = 0, Y = 0, Z = 0 },
                                ImageExtent = new Silk.NET.Vulkan.Extent3D 
                                { 
                                    Width = renderWidth, 
                                    Height = renderHeight, 
                                    Depth = 1 
                                }
                            };
                            
                            vk.CmdCopyBufferToImage(
                                vkCommandBuffer,
                                vkStagingBuffer,
                                vkImage,
                                Silk.NET.Vulkan.ImageLayout.TransferDstOptimal,
                                1,
                                &bufferImageCopy
                            );
                            
                            // Transition image to COLOR_ATTACHMENT
                            barrier.SrcAccessMask = Silk.NET.Vulkan.AccessFlags.TransferWriteBit;
                            barrier.DstAccessMask = Silk.NET.Vulkan.AccessFlags.ColorAttachmentReadBit;
                            barrier.OldLayout = Silk.NET.Vulkan.ImageLayout.TransferDstOptimal;
                            barrier.NewLayout = Silk.NET.Vulkan.ImageLayout.ColorAttachmentOptimal;
                            
                            vk.CmdPipelineBarrier(
                                vkCommandBuffer,
                                Silk.NET.Vulkan.PipelineStageFlags.TransferBit,
                                Silk.NET.Vulkan.PipelineStageFlags.ColorAttachmentOutputBit,
                                0, 0, null, 0, null, 1, &barrier
                            );
                            
                            vk.EndCommandBuffer(vkCommandBuffer);
                            
                            // Submit command buffer
                            fixed (Silk.NET.Vulkan.CommandBuffer* cmdBufPtr = &vkCommandBuffer)
                            {
                                var submitInfo = new Silk.NET.Vulkan.SubmitInfo
                                {
                                    SType = Silk.NET.Vulkan.StructureType.SubmitInfo,
                                    CommandBufferCount = 1,
                                    PCommandBuffers = cmdBufPtr
                                };
                                
                                vk.QueueSubmit(vkQueue, 1, &submitInfo, default);
                            }
                            vk.QueueWaitIdle(vkQueue);

                            // Release swapchain image
                            var releaseInfo = new SwapchainImageReleaseInfo
                            {
                                Type = StructureType.SwapchainImageReleaseInfo
                            };

                            xr.ReleaseSwapchainImage(xrSwapchains[eye], in releaseInfo);
                        }
                        
                        // Create a QUAD layer positioned at the player's feet showing the floor
                        // This is rendered to world space, not eye space
                        var graphicsDevice = Game1.graphics?.GraphicsDevice;
                        
                        // Calculate aspect ratio of rendered image
                        float aspectRatio = (float)renderWidth / (float)renderHeight;
                        float quadHeight = 10.0f; // 10 meters (more reasonable)
                        float quadWidth = quadHeight * aspectRatio; // Match aspect ratio
                        
                        if (frameCount % 120 == 0)
                            this.monitor.Log($"Quad: {quadWidth:F1}m x {quadHeight:F1}m (aspect {aspectRatio:F2})", LogLevel.Info);
                        
                        var quadLayer = new CompositionLayerQuad
                        {
                            Type = StructureType.CompositionLayerQuad,
                            LayerFlags = CompositionLayerFlags.BlendTextureSourceAlphaBit,
                            Space = xrSpace,
                            EyeVisibility = EyeVisibility.Both,
                            SubImage = new SwapchainSubImage
                            {
                                Swapchain = xrSwapchains[0], // Use first swapchain for both eyes
                                ImageRect = new Rect2Di
                                {
                                    Offset = new Offset2Di { X = 0, Y = 0 },
                                    Extent = new Extent2Di { Width = (int)renderWidth, Height = (int)renderHeight }
                                },
                                ImageArrayIndex = 0
                            },
                            Pose = new Posef
                            {
                                // Rotate to lie flat, facing UP
                                Orientation = new Quaternionf { X = -0.7071f, Y = 0, Z = 0, W = 0.7071f },
                                Position = new Vector3f 
                                { 
                                    X = 0,      // Centered on player
                                    Y = -1.6f,  // BELOW eye level (at feet)
                                    Z = 0       // Centered forward/back
                                }
                            },
                            Size = new Extent2Df { Width = quadWidth, Height = quadHeight }
                        };

                        layerPtr = (CompositionLayerBaseHeader*)&quadLayer;
                        layerCount = 1;
                    }
                }
                else
                {
                    if (frameCount % 120 == 0)
                        this.monitor.Log("Not rendering - ShouldRender is false", LogLevel.Info);
                }

                // End frame
                var frameEndInfo = new FrameEndInfo
                {
                    Type = StructureType.FrameEndInfo,
                    DisplayTime = frameState.PredictedDisplayTime,
                    EnvironmentBlendMode = EnvironmentBlendMode.Opaque,
                    LayerCount = layerCount,
                    Layers = (CompositionLayerBaseHeader**)&layerPtr
                };

                result = xr.EndFrame(xrSession, in frameEndInfo);
                if (result != Result.Success)
                {
                    if (frameCount % 60 == 0)
                        this.monitor.Log($"EndFrame failed: {result}", LogLevel.Warn);
                    return;
                }
                else if (frameCount % 120 == 0)
                {
                    this.monitor.Log($"Frame {frameCount} completed successfully", LogLevel.Info);
                }

                if (frameCount % 120 == 0)
                {
                    this.monitor.Log($"Frame {frameCount} - Rendering at {sessionState}", LogLevel.Info);
                }
            }
            catch (Exception ex)
            {
                if (frameCount % 60 == 0)
                    this.monitor.Log($"Frame error: {ex.Message}", LogLevel.Error);
            }
        }

        public void ToggleVR()
        {
            IsVRActive = !IsVRActive;
            if (IsVRActive && !isInitialized) Initialize();
        }

        public void Dispose()
        {
            this.monitor.Log("Cleaning up OpenXR + Vulkan...", LogLevel.Info);

            try
            {
                if (xrSpace.Handle != 0)
                    xr.DestroySpace(xrSpace);

                if (xrSession.Handle != 0)
                    xr.DestroySession(xrSession);

                if (xrInstance.Handle != 0)
                    xr.DestroyInstance(xrInstance);

                if (vkDevice.Handle != 0)
                    vk.DestroyDevice(vkDevice, null);

                if (vkInstance.Handle != 0)
                    vk.DestroyInstance(vkInstance, null);
            }
            catch (Exception ex)using System;
                                using System.Collections.Generic;
                                using System.IO;
                                using System.Linq;
                                using System.Runtime.InteropServices;
                                using Microsoft.Xna.Framework;
                                using Microsoft.Xna.Framework.Graphics;
                                using Silk.NET.Core.Contexts;
                                using Silk.NET.Core.Loader;
                                using StardewModdingAPI;
                                using StardewValley;
                                using Silk.NET.OpenXR;
                                using Silk.NET.Core.Native;
                                using VkInstance = Silk.NET.Vulkan.Instance;
                                using VkPhysicalDevice = Silk.NET.Vulkan.PhysicalDevice;
                                using VkDevice = Silk.NET.Vulkan.Device;
                                using VkQueue = Silk.NET.Vulkan.Queue;
                                using XrInstance = Silk.NET.OpenXR.Instance;
                                
                                namespace StardewVR
                                {
                                    public unsafe class VRRenderer : IDisposable
                                    {
                                        private readonly IMonitor monitor;
                                        private readonly ModConfig config;
                                        private readonly IModHelper helper;
                                
                                        // OpenXR objects
                                        private XR xr;
                                        private XrInstance xrInstance;
                                        private ulong xrSystemId;
                                        private Session xrSession;
                                        private Space xrSpace;
                                        private Swapchain[] xrSwapchains = new Swapchain[2]; // Left and right eye
                                        private List<Silk.NET.Vulkan.Image>[] swapchainImages = new List<Silk.NET.Vulkan.Image>[2]; // Vulkan images for each swapchain
                                
                                        // Vulkan objects
                                        private Silk.NET.Vulkan.Vk vk;
                                        private VkInstance vkInstance;
                                        private VkPhysicalDevice vkPhysicalDevice;
                                        private VkDevice vkDevice;
                                        private VkQueue vkQueue;
                                        
                                        private Silk.NET.Vulkan.CommandPool vkCommandPool;
                                        private Silk.NET.Vulkan.CommandBuffer vkCommandBuffer;
                                        
                                        // Staging buffer for copying game content to Vulkan
                                        private Silk.NET.Vulkan.Buffer vkStagingBuffer;
                                        private Silk.NET.Vulkan.DeviceMemory vkStagingMemory;
                                        private byte[] cpuImageData;
                                        private uint lastGameWidth = 0;
                                        private uint lastGameHeight = 0;
                                
                                        private uint renderWidth = 1920;
                                        private uint renderHeight = 1080;
                                
                                        public bool IsVRActive { get; private set; }
                                        private bool isInitialized = false;
                                        private int frameCount = 0;
                                
                                        private SessionState sessionState = SessionState.Unknown;
                                        private bool sessionRunning = false;
                                        
                                        // VR head tracking
                                        private Posef currentHeadPose;
                                        private bool hasValidHeadPose = false;
                                        
                                        // 3D world representation
                                        private VRWorld3D world3D;
                                        private SoftwareRenderer softwareRenderer;
                                        private TilesheetLoader tilesheetLoader;
                                        
                                        // Rendering mode
                                        private bool render3DMode = true; // Set to true to test 3D rendering
                                
                                        public VRRenderer(IMonitor monitor, ModConfig config, IModHelper helper)
                                        {
                                            this.monitor = monitor;
                                            this.config = config;
                                            this.helper = helper;
                                            this.world3D = new VRWorld3D(monitor);
                                            this.softwareRenderer = new SoftwareRenderer(monitor);
                                            this.tilesheetLoader = new TilesheetLoader(monitor, helper);
                                        }
                                
                                        public bool Initialize()
                                        {
                                            this.monitor.Log("=== OPENXR + VULKAN (SILK.NET) ===", LogLevel.Info);
                                            
                                            // Check what graphics API Stardew Valley is using
                                            var graphicsDevice = Game1.graphics?.GraphicsDevice;
                                            if (graphicsDevice != null)
                                            {
                                                this.monitor.Log($"Stardew Valley GraphicsDevice: {graphicsDevice.GetType().Name}", LogLevel.Info);
                                                this.monitor.Log($"  Adapter: {graphicsDevice.Adapter?.Description}", LogLevel.Info);
                                            }
                                
                                            try
                                            {
                                                // Initialize OpenXR
                                                if (!InitializeOpenXR())
                                                    return false;
                                
                                                // Initialize Vulkan with OpenXR
                                                if (!InitializeVulkan())
                                                    return false;
                                
                                                // Create OpenXR session
                                                if (!CreateSession())
                                                    return false;
                                
                                                this.isInitialized = true;
                                                this.IsVRActive = true;
                                
                                                this.monitor.Log("✓✓✓ OpenXR + Vulkan initialized! ✓✓✓", LogLevel.Info);
                                                this.monitor.Log("Put on your Quest and you should see rendering!", LogLevel.Info);
                                                return true;
                                            }
                                            catch (Exception ex)
                                            {
                                                this.monitor.Log($"Init error: {ex.Message}", LogLevel.Error);
                                                this.monitor.Log($"Stack: {ex.StackTrace}", LogLevel.Error);
                                                return false;
                                            }
                                        }
                                
                                        private class StardewModPathResolver : DefaultPathResolver
                                        {
                                            public StardewModPathResolver(IModHelper helper)
                                            {
                                                Func<string, IEnumerable<string>> stardewModResolver = name =>
                                                {
                                                    return new[]
                                                    {
                                                        Path.Combine(helper.DirectoryPath, name)
                                                    };
                                                };
                                                Resolvers.Add(stardewModResolver);
                                            }
                                        }
                                
                                        private XR GetApi()
                                        {
                                            var loader = LibraryLoader.GetPlatformDefaultLoader();
                                            return new XR(new DefaultNativeContext("openxr_loader.dll", loader, new StardewModPathResolver(helper)));
                                        }
                                
                                        private bool InitializeOpenXR()
                                        {
                                            this.monitor.Log("Initializing OpenXR...", LogLevel.Info);
                                
                                            xr = GetApi();
                                
                                            // Create instance with Vulkan extension
                                            var appInfo = new ApplicationInfo
                                            {
                                                ApplicationVersion = 1,
                                                EngineVersion = 1,
                                                ApiVersion = 0x0001000000000000UL // XR version 1.0
                                            };
                                
                                            // Copy strings into fixed buffers
                                            var appName = System.Text.Encoding.ASCII.GetBytes("StardewVR\0");
                                            var engineName = System.Text.Encoding.ASCII.GetBytes("StardewVR\0");
                                
                                            for (int i = 0; i < Math.Min(appName.Length, 128); i++)
                                                appInfo.ApplicationName[i] = appName[i];
                                
                                            for (int i = 0; i < Math.Min(engineName.Length, 128); i++)
                                                appInfo.EngineName[i] = engineName[i];
                                
                                            // Enable Vulkan extension - use enable2 which has the better functions
                                            var extensionNames = new[]
                                            {
                                                Marshal.StringToHGlobalAnsi("XR_KHR_vulkan_enable2")
                                            };
                                
                                            var extensionNamesPtr = Marshal.AllocHGlobal(IntPtr.Size * extensionNames.Length);
                                            for (int i = 0; i < extensionNames.Length; i++)
                                            {
                                                Marshal.WriteIntPtr(extensionNamesPtr, i * IntPtr.Size, extensionNames[i]);
                                            }
                                
                                            var instanceCreateInfo = new InstanceCreateInfo
                                            {
                                                Type = StructureType.InstanceCreateInfo,
                                                ApplicationInfo = appInfo,
                                                EnabledExtensionCount = (uint)extensionNames.Length,
                                                EnabledExtensionNames = (byte**)extensionNamesPtr,
                                                EnabledApiLayerCount = 0
                                            };
                                
                                            Result result = xr.CreateInstance(in instanceCreateInfo, ref xrInstance);
                                
                                            // Cleanup
                                            for (int i = 0; i < extensionNames.Length; i++)
                                                Marshal.FreeHGlobal(extensionNames[i]);
                                            Marshal.FreeHGlobal(extensionNamesPtr);
                                
                                            if (result != Result.Success)
                                            {
                                                this.monitor.Log($"OpenXR instance creation failed: {result}", LogLevel.Error);
                                                return false;
                                            }
                                
                                            this.monitor.Log("✓ OpenXR instance created with Vulkan extension", LogLevel.Info);
                                
                                            // Get system
                                            var systemGetInfo = new SystemGetInfo
                                            {
                                                Type = StructureType.SystemGetInfo,
                                                FormFactor = FormFactor.HeadMountedDisplay
                                            };
                                
                                            result = xr.GetSystem(xrInstance, in systemGetInfo, ref xrSystemId);
                                
                                            if (result != Result.Success)
                                            {
                                                this.monitor.Log($"Failed to get XR system: {result}", LogLevel.Error);
                                                return false;
                                            }
                                
                                            // Get system properties
                                            var systemProperties = new SystemProperties
                                            {
                                                Type = StructureType.SystemProperties
                                            };
                                
                                            xr.GetSystemProperties(xrInstance, xrSystemId, ref systemProperties);
                                
                                            string systemName = Marshal.PtrToStringAnsi((IntPtr)systemProperties.SystemName);
                                            this.monitor.Log($"✓ XR System: {systemName}", LogLevel.Info);
                                
                                            // Get recommended view configuration
                                            uint viewCount = 0;
                                            xr.EnumerateViewConfigurationView(xrInstance, xrSystemId, ViewConfigurationType.PrimaryStereo, 0, &viewCount, null);
                                
                                            var views = stackalloc ViewConfigurationView[(int)viewCount];
                                            for (int i = 0; i < viewCount; i++)
                                            {
                                                views[i].Type = StructureType.ViewConfigurationView;
                                            }
                                
                                            xr.EnumerateViewConfigurationView(xrInstance, xrSystemId, ViewConfigurationType.PrimaryStereo, viewCount, &viewCount, views);
                                
                                            renderWidth = views[0].RecommendedImageRectWidth;
                                            renderHeight = views[0].RecommendedImageRectHeight;
                                
                                            this.monitor.Log($"✓ Render size: {renderWidth}x{renderHeight}", LogLevel.Info);
                                            return true;
                                        }
                                
                                        private bool InitializeVulkan()
                                        {
                                            this.monitor.Log("Initializing Vulkan for OpenXR...", LogLevel.Info);
                                
                                            vk = Silk.NET.Vulkan.Vk.GetApi();
                                
                                            // We need to get the actual vkGetInstanceProcAddr function pointer
                                            // The Silk.NET Vk context should have it
                                            IntPtr vkGetInstanceProcAddrPtr = IntPtr.Zero;
                                            
                                            // Try to get it from the Vulkan loader DLL directly
                                            try
                                            {
                                                // Load vulkan-1.dll
                                                IntPtr vulkanModule = NativeLibrary.Load("vulkan-1.dll");
                                                vkGetInstanceProcAddrPtr = NativeLibrary.GetExport(vulkanModule, "vkGetInstanceProcAddr");
                                                this.monitor.Log($"✓ Got vkGetInstanceProcAddr: {vkGetInstanceProcAddrPtr}", LogLevel.Info);
                                            }
                                            catch (Exception ex)
                                            {
                                                this.monitor.Log($"Failed to load vkGetInstanceProcAddr: {ex.Message}", LogLevel.Error);
                                                return false;
                                            }
                                
                                            // Get xrCreateVulkanInstanceKHR function (from enable2 extension)
                                            Silk.NET.Core.PfnVoidFunction createInstanceFunc = default;
                                            IntPtr createInstanceName = Marshal.StringToHGlobalAnsi("xrCreateVulkanInstanceKHR");
                                            Result xrResult = xr.GetInstanceProcAddr(xrInstance, (byte*)createInstanceName, &createInstanceFunc);
                                            Marshal.FreeHGlobal(createInstanceName);
                                
                                            if (xrResult != Result.Success || createInstanceFunc.Handle == null)
                                            {
                                                this.monitor.Log($"Failed to get xrCreateVulkanInstanceKHR: {xrResult}", LogLevel.Error);
                                                return false;
                                            }
                                
                                            // Prepare Vulkan instance create info
                                            IntPtr vkAppNamePtr = Marshal.StringToHGlobalAnsi("StardewVR");
                                            IntPtr vkEngineNamePtr = Marshal.StringToHGlobalAnsi("StardewVR");
                                
                                            var vkAppInfo = new Silk.NET.Vulkan.ApplicationInfo
                                            {
                                                SType = Silk.NET.Vulkan.StructureType.ApplicationInfo,
                                                PApplicationName = (byte*)vkAppNamePtr,
                                                ApplicationVersion = Silk.NET.Vulkan.Vk.MakeVersion(1, 0, 0),
                                                PEngineName = (byte*)vkEngineNamePtr,
                                                EngineVersion = Silk.NET.Vulkan.Vk.MakeVersion(1, 0, 0),
                                                ApiVersion = Silk.NET.Vulkan.Vk.Version12
                                            };
                                
                                            var vkInstanceCreateInfo = new Silk.NET.Vulkan.InstanceCreateInfo
                                            {
                                                SType = Silk.NET.Vulkan.StructureType.InstanceCreateInfo,
                                                PApplicationInfo = &vkAppInfo
                                            };
                                
                                            // Call xrCreateVulkanInstanceKHR
                                            // Convert IntPtr to PfnVoidFunction by reinterpreting the bytes
                                            Silk.NET.Core.PfnVoidFunction pfnGetInstanceProcAddr = default;
                                            *(IntPtr*)&pfnGetInstanceProcAddr = vkGetInstanceProcAddrPtr;
                                            
                                            var createInfo = new VulkanInstanceCreateInfoKHR
                                            {
                                                Type = StructureType.VulkanInstanceCreateInfoKhr,
                                                SystemId = xrSystemId,
                                                CreateFlags = 0,
                                                PfnGetInstanceProcAddr = pfnGetInstanceProcAddr,
                                                VulkanCreateInfo = &vkInstanceCreateInfo
                                            };
                                
                                            Silk.NET.Vulkan.Instance vkInstanceResult = default;
                                            Silk.NET.Vulkan.Result vkCreateResult = default;
                                
                                            delegate* unmanaged<XrInstance, VulkanInstanceCreateInfoKHR*, Silk.NET.Vulkan.Instance*, Silk.NET.Vulkan.Result*, int> createVkInstance =
                                                (delegate* unmanaged<XrInstance, VulkanInstanceCreateInfoKHR*, Silk.NET.Vulkan.Instance*, Silk.NET.Vulkan.Result*, int>)createInstanceFunc.Handle;
                                
                                            int callResult = createVkInstance(xrInstance, &createInfo, &vkInstanceResult, &vkCreateResult);
                                
                                            Marshal.FreeHGlobal(vkAppNamePtr);
                                            Marshal.FreeHGlobal(vkEngineNamePtr);
                                
                                            if (callResult != 0 || vkCreateResult != Silk.NET.Vulkan.Result.Success)
                                            {
                                                this.monitor.Log($"xrCreateVulkanInstanceKHR failed: XR={callResult}, VK={vkCreateResult}", LogLevel.Error);
                                                this.monitor.Log($"  XR error code: {callResult} (0 = success, negative = error)", LogLevel.Error);
                                                this.monitor.Log($"  VK result: {vkCreateResult}", LogLevel.Error);
                                                this.monitor.Log($"  SystemId: {xrSystemId}", LogLevel.Error);
                                                return false;
                                            }
                                
                                            vkInstance = vkInstanceResult;
                                            this.monitor.Log("✓ Vulkan instance created via OpenXR", LogLevel.Info);
                                
                                            // Get xrGetVulkanGraphicsDevice2KHR function
                                            Silk.NET.Core.PfnVoidFunction getDeviceFunc = default;
                                            IntPtr getDeviceName = Marshal.StringToHGlobalAnsi("xrGetVulkanGraphicsDevice2KHR");
                                            xrResult = xr.GetInstanceProcAddr(xrInstance, (byte*)getDeviceName, &getDeviceFunc);
                                            Marshal.FreeHGlobal(getDeviceName);
                                
                                            if (xrResult != Result.Success || getDeviceFunc.Handle == null)
                                            {
                                                this.monitor.Log($"Failed to get xrGetVulkanGraphicsDevice2KHR: {xrResult}", LogLevel.Error);
                                                return false;
                                            }
                                
                                            // Get physical device from OpenXR
                                            var getDeviceInfo = new VulkanGraphicsDeviceGetInfoKHR
                                            {
                                                Type = StructureType.VulkanGraphicsDeviceGetInfoKhr,
                                                SystemId = xrSystemId,
                                                VulkanInstance = new Silk.NET.Core.Native.VkHandle(vkInstance.Handle)
                                            };
                                
                                            Silk.NET.Vulkan.PhysicalDevice vkPhysicalDeviceResult = default;
                                
                                            delegate* unmanaged<XrInstance, VulkanGraphicsDeviceGetInfoKHR*, Silk.NET.Vulkan.PhysicalDevice*, int> getVkDevice =
                                                (delegate* unmanaged<XrInstance, VulkanGraphicsDeviceGetInfoKHR*, Silk.NET.Vulkan.PhysicalDevice*, int>)getDeviceFunc.Handle;
                                
                                            callResult = getVkDevice(xrInstance, &getDeviceInfo, &vkPhysicalDeviceResult);
                                
                                            if (callResult != 0)
                                            {
                                                this.monitor.Log($"xrGetVulkanGraphicsDevice2KHR failed: {callResult}", LogLevel.Error);
                                                return false;
                                            }
                                
                                            vkPhysicalDevice = vkPhysicalDeviceResult;
                                
                                            Silk.NET.Vulkan.PhysicalDeviceProperties props;
                                            vk.GetPhysicalDeviceProperties(vkPhysicalDevice, out props);
                                            string deviceName = Marshal.PtrToStringAnsi((IntPtr)props.DeviceName);
                                
                                            this.monitor.Log($"✓ Vulkan GPU from OpenXR: {deviceName}", LogLevel.Info);
                                
                                            // Get xrCreateVulkanDeviceKHR function
                                            Silk.NET.Core.PfnVoidFunction createDeviceFunc = default;
                                            IntPtr createDeviceName = Marshal.StringToHGlobalAnsi("xrCreateVulkanDeviceKHR");
                                            xrResult = xr.GetInstanceProcAddr(xrInstance, (byte*)createDeviceName, &createDeviceFunc);
                                            Marshal.FreeHGlobal(createDeviceName);
                                
                                            if (xrResult != Result.Success || createDeviceFunc.Handle == null)
                                            {
                                                this.monitor.Log($"Failed to get xrCreateVulkanDeviceKHR: {xrResult}", LogLevel.Error);
                                                return false;
                                            }
                                
                                            // Create logical device via OpenXR
                                            var queueCreateInfo = new Silk.NET.Vulkan.DeviceQueueCreateInfo
                                            {
                                                SType = Silk.NET.Vulkan.StructureType.DeviceQueueCreateInfo,
                                                QueueFamilyIndex = 0,
                                                QueueCount = 1
                                            };
                                
                                            float queuePriority = 1.0f;
                                            queueCreateInfo.PQueuePriorities = &queuePriority;
                                
                                            var deviceCreateInfo = new Silk.NET.Vulkan.DeviceCreateInfo
                                            {
                                                SType = Silk.NET.Vulkan.StructureType.DeviceCreateInfo,
                                                QueueCreateInfoCount = 1,
                                                PQueueCreateInfos = &queueCreateInfo
                                            };
                                
                                            var createDeviceInfo = new VulkanDeviceCreateInfoKHR
                                            {
                                                Type = StructureType.VulkanDeviceCreateInfoKhr,
                                                SystemId = xrSystemId,
                                                CreateFlags = 0,
                                                PfnGetInstanceProcAddr = pfnGetInstanceProcAddr,
                                                VulkanPhysicalDevice = new Silk.NET.Core.Native.VkHandle(vkPhysicalDevice.Handle),
                                                VulkanCreateInfo = &deviceCreateInfo
                                            };
                                
                                            Silk.NET.Vulkan.Device vkDeviceResult = default;
                                            Silk.NET.Vulkan.Result vkDeviceCreateResult = default;
                                
                                            delegate* unmanaged<XrInstance, VulkanDeviceCreateInfoKHR*, Silk.NET.Vulkan.Device*, Silk.NET.Vulkan.Result*, int> createVkDevice =
                                                (delegate* unmanaged<XrInstance, VulkanDeviceCreateInfoKHR*, Silk.NET.Vulkan.Device*, Silk.NET.Vulkan.Result*, int>)createDeviceFunc.Handle;
                                
                                            callResult = createVkDevice(xrInstance, &createDeviceInfo, &vkDeviceResult, &vkDeviceCreateResult);
                                
                                            if (callResult != 0 || vkDeviceCreateResult != Silk.NET.Vulkan.Result.Success)
                                            {
                                                this.monitor.Log($"xrCreateVulkanDeviceKHR failed: XR={callResult}, VK={vkDeviceCreateResult}", LogLevel.Error);
                                                return false;
                                            }
                                
                                            vkDevice = vkDeviceResult;
                                            this.monitor.Log("✓ Vulkan device created via OpenXR", LogLevel.Info);
                                
                                            // Get queue
                                            vk.GetDeviceQueue(vkDevice, 0, 0, out vkQueue);
                                
                                            this.monitor.Log("✓ Vulkan device created via OpenXR", LogLevel.Info);
                                            
                                            // Create command pool
                                            var commandPoolCreateInfo = new Silk.NET.Vulkan.CommandPoolCreateInfo
                                            {
                                                SType = Silk.NET.Vulkan.StructureType.CommandPoolCreateInfo,
                                                QueueFamilyIndex = 0,
                                                Flags = Silk.NET.Vulkan.CommandPoolCreateFlags.ResetCommandBufferBit
                                            };
                                            
                                            Silk.NET.Vulkan.Result vkRes = vk.CreateCommandPool(vkDevice, in commandPoolCreateInfo, null, out vkCommandPool);
                                            if (vkRes != Silk.NET.Vulkan.Result.Success)
                                            {
                                                this.monitor.Log($"Failed to create command pool: {vkRes}", LogLevel.Error);
                                                return false;
                                            }
                                            
                                            // Allocate command buffer
                                            var commandBufferAllocateInfo = new Silk.NET.Vulkan.CommandBufferAllocateInfo
                                            {
                                                SType = Silk.NET.Vulkan.StructureType.CommandBufferAllocateInfo,
                                                CommandPool = vkCommandPool,
                                                Level = Silk.NET.Vulkan.CommandBufferLevel.Primary,
                                                CommandBufferCount = 1
                                            };
                                            
                                            vkRes = vk.AllocateCommandBuffers(vkDevice, in commandBufferAllocateInfo, out vkCommandBuffer);
                                            if (vkRes != Silk.NET.Vulkan.Result.Success)
                                            {
                                                this.monitor.Log($"Failed to allocate command buffer: {vkRes}", LogLevel.Error);
                                                return false;
                                            }
                                            
                                            this.monitor.Log("✓ Vulkan command pool and buffer created", LogLevel.Info);
                                
                                            return true;
                                        }
                                
                                        private bool CreateSession()
                                        {
                                            this.monitor.Log("Creating OpenXR session...", LogLevel.Info);
                                
                                            // IMPORTANT: Get Vulkan graphics requirements BEFORE creating session
                                            var graphicsRequirements = new GraphicsRequirementsVulkanKHR
                                            {
                                                Type = StructureType.GraphicsRequirementsVulkanKhr
                                            };
                                
                                            // Get the function pointer for xrGetVulkanGraphicsRequirements2KHR (enable2 version)
                                            Silk.NET.Core.PfnVoidFunction funcPtr = default;
                                            IntPtr namePtr = Marshal.StringToHGlobalAnsi("xrGetVulkanGraphicsRequirements2KHR");
                                            Result result = xr.GetInstanceProcAddr(xrInstance, (byte*)namePtr, &funcPtr);
                                            Marshal.FreeHGlobal(namePtr);
                                
                                            if (result != Result.Success || funcPtr.Handle == null)
                                            {
                                                this.monitor.Log($"Failed to get xrGetVulkanGraphicsRequirements2KHR: {result}", LogLevel.Error);
                                                return false;
                                            }
                                
                                            // Call the function
                                            delegate* unmanaged<XrInstance, ulong, GraphicsRequirementsVulkanKHR*, int> getVulkanRequirements =
                                                (delegate* unmanaged<XrInstance, ulong, GraphicsRequirementsVulkanKHR*, int>)funcPtr.Handle;
                                
                                            int callResult = getVulkanRequirements(xrInstance, xrSystemId, &graphicsRequirements);
                                
                                            if (callResult != 0)
                                            {
                                                this.monitor.Log($"GetVulkanGraphicsRequirements failed: {callResult}", LogLevel.Error);
                                                return false;
                                            }
                                
                                            this.monitor.Log($"✓ Vulkan requirements obtained", LogLevel.Info);
                                            this.monitor.Log($"  Min API version: {graphicsRequirements.MinApiVersionSupported}", LogLevel.Info);
                                            this.monitor.Log($"  Max API version: {graphicsRequirements.MaxApiVersionSupported}", LogLevel.Info);
                                
                                            // Create session with Vulkan binding
                                            var graphicsBinding = new GraphicsBindingVulkanKHR
                                            {
                                                Type = StructureType.GraphicsBindingVulkanKhr,
                                                Instance = new Silk.NET.Core.Native.VkHandle(vkInstance.Handle),
                                                PhysicalDevice = new Silk.NET.Core.Native.VkHandle(vkPhysicalDevice.Handle),
                                                Device = new Silk.NET.Core.Native.VkHandle(vkDevice.Handle),
                                                QueueFamilyIndex = 0,
                                                QueueIndex = 0
                                            };
                                
                                            var sessionCreateInfo = new SessionCreateInfo
                                            {
                                                Type = StructureType.SessionCreateInfo,
                                                Next = &graphicsBinding,
                                                SystemId = xrSystemId
                                            };
                                
                                            result = xr.CreateSession(xrInstance, in sessionCreateInfo, ref xrSession);
                                
                                            if (result != Result.Success)
                                            {
                                                this.monitor.Log($"Session creation failed: {result}", LogLevel.Error);
                                                return false;
                                            }
                                
                                            this.monitor.Log("✓ OpenXR session created", LogLevel.Info);
                                
                                            // Create reference space
                                            var spaceCreateInfo = new ReferenceSpaceCreateInfo
                                            {
                                                Type = StructureType.ReferenceSpaceCreateInfo,
                                                ReferenceSpaceType = ReferenceSpaceType.Local,
                                                PoseInReferenceSpace = new Posef
                                                {
                                                    Orientation = new Quaternionf { X = 0, Y = 0, Z = 0, W = 1 },
                                                    Position = new Vector3f { X = 0, Y = 0, Z = 0 }
                                                }
                                            };
                                
                                            result = xr.CreateReferenceSpace(xrSession, in spaceCreateInfo, ref xrSpace);
                                
                                            if (result != Result.Success)
                                            {
                                                this.monitor.Log($"Space creation failed: {result}", LogLevel.Error);
                                                return false;
                                            }
                                
                                            this.monitor.Log("✓ Reference space created", LogLevel.Info);
                                
                                            // DON'T call BeginSession here - wait for the Ready state
                                            // BeginSession will be called in UpdateTracking when state changes to Ready
                                            
                                            // Create swapchains for rendering
                                            if (!CreateSwapchains())
                                                return false;
                                
                                            // Create staging buffer AFTER we know the final render resolution
                                            if (!CreateStagingBuffer())
                                                return false;
                                
                                            this.monitor.Log("✓ Session initialized (waiting for Ready state)", LogLevel.Info);
                                            
                                            // Poll events once to check initial state
                                            this.monitor.Log($"Current session state before polling: {sessionState}", LogLevel.Info);
                                            UpdateTracking();
                                            this.monitor.Log($"Session state after polling: {sessionState}", LogLevel.Info);
                                            
                                            // If we're already at Ready state, begin the session now
                                            if (sessionState == SessionState.Ready && !sessionRunning)
                                            {
                                                this.monitor.Log("Attempting to begin session...", LogLevel.Info);
                                                
                                                var sessionBeginInfo = new SessionBeginInfo
                                                {
                                                    Type = StructureType.SessionBeginInfo,
                                                    PrimaryViewConfigurationType = ViewConfigurationType.PrimaryStereo
                                                };
                                
                                                result = xr.BeginSession(xrSession, in sessionBeginInfo);
                                
                                                this.monitor.Log($"BeginSession result: {result}", LogLevel.Info);
                                                
                                                if (result == Result.Success)
                                                {
                                                    sessionRunning = true;
                                                    this.monitor.Log("✓ Session started immediately!", LogLevel.Info);
                                                }
                                                else
                                                {
                                                    this.monitor.Log($"BeginSession failed: {result}", LogLevel.Error);
                                                }
                                            }
                                            else
                                            {
                                                this.monitor.Log($"Not starting session: state={sessionState}, running={sessionRunning}", LogLevel.Info);
                                            }
                                            
                                            return true;
                                        }
                                
                                        private bool CreateSwapchains()
                                        {
                                            this.monitor.Log("Creating swapchains...", LogLevel.Info);
                                
                                            // Get the actual game resolution NOW (not during OpenXR init)
                                            var graphicsDevice = Game1.graphics?.GraphicsDevice;
                                            if (graphicsDevice != null)
                                            {
                                                renderWidth = (uint)graphicsDevice.Viewport.Width;
                                                renderHeight = (uint)graphicsDevice.Viewport.Height;
                                                this.monitor.Log($"Using game resolution for swapchains: {renderWidth}x{renderHeight}", LogLevel.Info);
                                            }
                                            else
                                            {
                                                this.monitor.Log($"WARNING: Game not ready, using default resolution: {renderWidth}x{renderHeight}", LogLevel.Warn);
                                            }
                                
                                            // We need 2 swapchains (left and right eye)
                                            for (int eye = 0; eye < 2; eye++)
                                            {
                                                var swapchainCreateInfo = new SwapchainCreateInfo
                                                {
                                                    Type = StructureType.SwapchainCreateInfo,
                                                    UsageFlags = SwapchainUsageFlags.ColorAttachmentBit | SwapchainUsageFlags.TransferDstBit,
                                                    Format = 44, // VK_FORMAT_R8G8B8A8_SRGB
                                                    SampleCount = 1,
                                                    Width = renderWidth,
                                                    Height = renderHeight,
                                                    FaceCount = 1,
                                                    ArraySize = 1,
                                                    MipCount = 1
                                                };
                                
                                                Result result = xr.CreateSwapchain(xrSession, in swapchainCreateInfo, ref xrSwapchains[eye]);
                                
                                                if (result != Result.Success)
                                                {
                                                    this.monitor.Log($"Failed to create swapchain {eye}: {result}", LogLevel.Error);
                                                    return false;
                                                }
                                
                                                this.monitor.Log($"✓ Swapchain {eye} created", LogLevel.Info);
                                
                                                // Enumerate swapchain images
                                                uint imageCount = 0;
                                                result = xr.EnumerateSwapchainImages(xrSwapchains[eye], 0, &imageCount, null);
                                                
                                                if (result != Result.Success)
                                                {
                                                    this.monitor.Log($"Failed to get swapchain image count: {result}", LogLevel.Error);
                                                    return false;
                                                }
                                
                                                this.monitor.Log($"  Swapchain {eye} has {imageCount} images", LogLevel.Info);
                                
                                                // Get the actual Vulkan images
                                                var swapchainVkImages = stackalloc SwapchainImageVulkanKHR[(int)imageCount];
                                                for (int i = 0; i < imageCount; i++)
                                                {
                                                    swapchainVkImages[i].Type = StructureType.SwapchainImageVulkanKhr;
                                                }
                                
                                                result = xr.EnumerateSwapchainImages(xrSwapchains[eye], imageCount, &imageCount, (SwapchainImageBaseHeader*)swapchainVkImages);
                                
                                                if (result != Result.Success)
                                                {
                                                    this.monitor.Log($"Failed to enumerate swapchain images: {result}", LogLevel.Error);
                                                    return false;
                                                }
                                
                                                // Store the images
                                                swapchainImages[eye] = new List<Silk.NET.Vulkan.Image>();
                                                for (int i = 0; i < imageCount; i++)
                                                {
                                                    var vkImage = new Silk.NET.Vulkan.Image(swapchainVkImages[i].Image);
                                                    swapchainImages[eye].Add(vkImage);
                                                    this.monitor.Log($"  Image {i}: Handle={vkImage.Handle}", LogLevel.Info);
                                                }
                                            }
                                
                                            return true;
                                        }
                                
                                        private bool CreateStagingBuffer()
                                        {
                                            this.monitor.Log("Creating staging buffer...", LogLevel.Info);
                                            
                                            // Create staging buffer for game content transfer
                                            ulong stagingBufferSize = renderWidth * renderHeight * 4; // RGBA8
                                            
                                            var bufferCreateInfo = new Silk.NET.Vulkan.BufferCreateInfo
                                            {
                                                SType = Silk.NET.Vulkan.StructureType.BufferCreateInfo,
                                                Size = stagingBufferSize,
                                                Usage = Silk.NET.Vulkan.BufferUsageFlags.TransferSrcBit,
                                                SharingMode = Silk.NET.Vulkan.SharingMode.Exclusive
                                            };
                                            
                                            Silk.NET.Vulkan.Result vkRes = vk.CreateBuffer(vkDevice, in bufferCreateInfo, null, out vkStagingBuffer);
                                            if (vkRes != Silk.NET.Vulkan.Result.Success)
                                            {
                                                this.monitor.Log($"Failed to create staging buffer: {vkRes}", LogLevel.Error);
                                                return false;
                                            }
                                            
                                            // Get memory requirements
                                            Silk.NET.Vulkan.MemoryRequirements memReqs;
                                            vk.GetBufferMemoryRequirements(vkDevice, vkStagingBuffer, out memReqs);
                                            
                                            // Find host-visible memory type
                                            Silk.NET.Vulkan.PhysicalDeviceMemoryProperties memProps;
                                            vk.GetPhysicalDeviceMemoryProperties(vkPhysicalDevice, out memProps);
                                            
                                            uint memoryTypeIndex = 0;
                                            bool foundMemoryType = false;
                                            for (uint i = 0; i < memProps.MemoryTypeCount; i++)
                                            {
                                                if ((memReqs.MemoryTypeBits & (1 << (int)i)) != 0 &&
                                                    (memProps.MemoryTypes[(int)i].PropertyFlags & 
                                                     (Silk.NET.Vulkan.MemoryPropertyFlags.HostVisibleBit | 
                                                      Silk.NET.Vulkan.MemoryPropertyFlags.HostCoherentBit)) ==
                                                     (Silk.NET.Vulkan.MemoryPropertyFlags.HostVisibleBit | 
                                                      Silk.NET.Vulkan.MemoryPropertyFlags.HostCoherentBit))
                                                {
                                                    memoryTypeIndex = i;
                                                    foundMemoryType = true;
                                                    break;
                                                }
                                            }
                                            
                                            if (!foundMemoryType)
                                            {
                                                this.monitor.Log("Failed to find suitable memory type", LogLevel.Error);
                                                return false;
                                            }
                                            
                                            // Allocate memory
                                            var allocInfo = new Silk.NET.Vulkan.MemoryAllocateInfo
                                            {
                                                SType = Silk.NET.Vulkan.StructureType.MemoryAllocateInfo,
                                                AllocationSize = memReqs.Size,
                                                MemoryTypeIndex = memoryTypeIndex
                                            };
                                            
                                            vkRes = vk.AllocateMemory(vkDevice, in allocInfo, null, out vkStagingMemory);
                                            if (vkRes != Silk.NET.Vulkan.Result.Success)
                                            {
                                                this.monitor.Log($"Failed to allocate staging memory: {vkRes}", LogLevel.Error);
                                                return false;
                                            }
                                            
                                            vk.BindBufferMemory(vkDevice, vkStagingBuffer, vkStagingMemory, 0);
                                            
                                            cpuImageData = new byte[stagingBufferSize];
                                            this.monitor.Log($"✓ Staging buffer created: {renderWidth}x{renderHeight} = {stagingBufferSize} bytes", LogLevel.Info);
                                            
                                            return true;
                                        }
                                
                                        public void UpdateTracking()
                                        {
                                            if (!IsVRActive || !isInitialized) return;
                                
                                            // Poll events
                                            var eventData = new EventDataBuffer
                                            {
                                                Type = StructureType.EventDataBuffer
                                            };
                                
                                            while (xr.PollEvent(xrInstance, &eventData) == Result.Success) {
                                                if (eventData.Type == StructureType.EventDataSessionStateChanged)
                                                {
                                                    var stateEvent = (EventDataSessionStateChanged*)&eventData;
                                                    var oldState = sessionState;
                                                    sessionState = stateEvent->State;
                                
                                                    this.monitor.Log($"Session state: {oldState} -> {sessionState}", LogLevel.Info);
                                                }
                                            }
                                
                                            // Check if we need to start the session (whether from event or just checking)
                                            if (sessionState == SessionState.Ready && !sessionRunning)
                                            {
                                                this.monitor.Log("Session is Ready, starting session...", LogLevel.Info);
                                                
                                                var sessionBeginInfo = new SessionBeginInfo
                                                {
                                                    Type = StructureType.SessionBeginInfo,
                                                    PrimaryViewConfigurationType = ViewConfigurationType.PrimaryStereo
                                                };
                                
                                                Result result = xr.BeginSession(xrSession, in sessionBeginInfo);
                                
                                                if (result == Result.Success)
                                                {
                                                    sessionRunning = true;
                                                    this.monitor.Log("✓ Session started!", LogLevel.Info);
                                                }
                                                else
                                                {
                                                    this.monitor.Log($"BeginSession failed: {result}", LogLevel.Error);
                                                }
                                            }
                                            else if (sessionState == SessionState.Stopping && sessionRunning)
                                            {
                                                // End the session when it's stopping
                                                xr.EndSession(xrSession);
                                                sessionRunning = false;
                                                this.monitor.Log("Session ended - VR mode closed", LogLevel.Info);
                                            }
                                            else if (sessionState == SessionState.Exiting)
                                            {
                                                // User has quit VR - exit the game
                                                this.monitor.Log("VR session exiting - closing game...", LogLevel.Info);
                                                Game1.quit = true;
                                            }
                                            else if (sessionState == SessionState.LossPending)
                                            {
                                                // VR connection lost
                                                this.monitor.Log("VR session loss pending - closing game...", LogLevel.Warn);
                                                Game1.quit = true;
                                            }
                                        }
                                
                                        public void RenderWorldVR(SpriteBatch spriteBatch) { }
                                        
                                        public void ExploreCurrentMap()
                                        {
                                            var location = Game1.currentLocation;
                                            if (location == null)
                                            {
                                                this.monitor.Log("No current location!", LogLevel.Warn);
                                                return;
                                            }
                                
                                            this.monitor.Log($"=== EXPLORING MAP: {location.Name} ===", LogLevel.Info);
                                            this.monitor.Log($"Map size: {location.Map.DisplayWidth}x{location.Map.DisplayHeight} pixels", LogLevel.Info);
                                            this.monitor.Log($"Tiles per tile: 64x64 pixels (standard)", LogLevel.Info);
                                            
                                            // Get layers
                                            this.monitor.Log($"Total layers: {location.Map.Layers.Count}", LogLevel.Info);
                                            foreach (var layer in location.Map.Layers)
                                            {
                                                this.monitor.Log($"  - Layer '{layer.Id}': {layer.LayerWidth}x{layer.LayerHeight} tiles", LogLevel.Info);
                                            }
                                
                                            // Get player position
                                            var playerPos = Game1.player.Position;
                                            var playerTile = new Microsoft.Xna.Framework.Point((int)(playerPos.X / 64), (int)(playerPos.Y / 64));
                                            this.monitor.Log($"Player tile position: ({playerTile.X}, {playerTile.Y})", LogLevel.Info);
                                            
                                            // Sample tiles around player (5x5 area)
                                            this.monitor.Log("Sampling 5x5 area around player:", LogLevel.Info);
                                            
                                            var backLayer = location.Map.GetLayer("Back");
                                            var buildingsLayer = location.Map.GetLayer("Buildings");
                                            var frontLayer = location.Map.GetLayer("Front");
                                            
                                            for (int dy = -2; dy <= 2; dy++)
                                            {
                                                for (int dx = -2; dx <= 2; dx++)
                                                {
                                                    int x = playerTile.X + dx;
                                                    int y = playerTile.Y + dy;
                                                    
                                                    if (x < 0 || y < 0 || x >= backLayer.LayerWidth || y >= backLayer.LayerHeight)
                                                        continue;
                                                    
                                                    var backTile = backLayer?.Tiles[x, y];
                                                    var buildingTile = buildingsLayer?.Tiles[x, y];
                                                    var frontTile = frontLayer?.Tiles[x, y];
                                                    
                                                    if (dx == 0 && dy == 0)
                                                    {
                                                        this.monitor.Log($"  [{x},{y}] (PLAYER):", LogLevel.Info);
                                                    }
                                                    else if (backTile != null || buildingTile != null || frontTile != null)
                                                    {
                                                        this.monitor.Log($"  [{x},{y}]:", LogLevel.Info);
                                                    }
                                                    else
                                                    {
                                                        continue;
                                                    }
                                                    
                                                    if (backTile != null)
                                                    {
                                                        this.monitor.Log($"    Back: TileIndex={backTile.TileIndex}, Sheet={backTile.TileSheet?.Id ?? "null"}", LogLevel.Info);
                                                    }
                                                    
                                                    if (buildingTile != null)
                                                    {
                                                        this.monitor.Log($"    Buildings: TileIndex={buildingTile.TileIndex}, Sheet={buildingTile.TileSheet?.Id ?? "null"}", LogLevel.Info);
                                                    }
                                                    
                                                    if (frontTile != null)
                                                    {
                                                        this.monitor.Log($"    Front: TileIndex={frontTile.TileIndex}, Sheet={frontTile.TileSheet?.Id ?? "null"}", LogLevel.Info);
                                                    }
                                                }
                                            }
                                            
                                            // List available tilesheets
                                            this.monitor.Log("Available tilesheets:", LogLevel.Info);
                                            foreach (var tilesheet in location.Map.TileSheets)
                                            {
                                                this.monitor.Log($"  - '{tilesheet.Id}': {tilesheet.ImageSource}, {tilesheet.SheetWidth}x{tilesheet.SheetHeight} pixels, {tilesheet.TileCount} tiles total", LogLevel.Info);
                                            }
                                
                                            this.monitor.Log("=== EXPLORATION COMPLETE ===", LogLevel.Info);
                                            
                                            // Now build the 3D world representation
                                            this.monitor.Log("Building 3D world...", LogLevel.Info);
                                            world3D.BuildSimple3DWorld();
                                        }
                                        
                                        /// <summary>
                                        /// Render 3D world for a specific eye - using FIXED camera, OpenXR handles head tracking
                                        /// </summary>
                                        private void Render3DWorldForEye(int eye)
                                        {
                                            // Initialize software renderer with our pixel buffer
                                            softwareRenderer.Initialize((int)renderWidth, (int)renderHeight, cpuImageData);
                                            
                                            // Clear to sky blue
                                            softwareRenderer.Clear(135, 206, 235);
                                            
                                            // Use head-tracked first-person camera
                                            var playerPosVec = Game1.player.Position;
                                            
                                            // For the quad layer: render bird's eye view looking down
                                            // The quad will be positioned horizontally at player's feet
                                            Vector3 cameraPos = new Vector3(
                                                (playerPosVec.X / 64.0f) * 0.64f,
                                                5.0f,  // Above
                                                -(playerPosVec.Y / 64.0f) * 0.64f
                                            );
                                            
                                            // Look straight down
                                            Vector3 lookAt = new Vector3(
                                                (playerPosVec.X / 64.0f) * 0.64f,
                                                0.0f,
                                                -(playerPosVec.Y / 64.0f) * 0.64f
                                            );
                                            
                                            softwareRenderer.SetCamera(cameraPos, lookAt);
                                            
                                            // Render each floor tile WITH TEXTURES
                                            int tilesRendered = 0;
                                            var location = Game1.currentLocation;
                                            if (location != null)
                                            {
                                                var backLayer = location.Map.GetLayer("Back");
                                                var playerPos = Game1.player.Position;
                                                var playerTile = new Microsoft.Xna.Framework.Point((int)(playerPos.X / 64), (int)(playerPos.Y / 64));
                                                
                                                // Render 20x20 area (10 tiles in each direction)
                                                int radius = 10;
                                                for (int dy = -radius; dy <= radius; dy++)
                                                {
                                                    for (int dx = -radius; dx <= radius; dx++)
                                                    {
                                                        int tileX = playerTile.X + dx;
                                                        int tileY = playerTile.Y + dy;
                                                        
                                                        if (tileX >= 0 && tileY >= 0 && tileX < backLayer.LayerWidth && tileY < backLayer.LayerHeight)
                                                        {
                                                            var tile = backLayer.Tiles[tileX, tileY];
                                                            if (tile != null)
                                                            {
                                                                Vector3 worldPos = new Vector3(tileX * 0.64f, 0.0f, -tileY * 0.64f);
                                                                
                                                                // Get the correct tilesheet path from ImageSource
                                                                string tilesheetPath = tile.TileSheet.ImageSource;
                                                                
                                                                // Get tile size - might need to calculate from sheet dimensions
                                                                int tileSheetTileWidth = 16; // Default for Stardew
                                                                int tileSheetTileHeight = 16;
                                                                
                                                                // Try to get from tilesheet properties
                                                                try
                                                                {
                                                                    // Access SheetWidth/SheetHeight which are the dimensions
                                                                    var sheetWidth = tile.TileSheet.SheetWidth;
                                                                    var sheetHeight = tile.TileSheet.SheetHeight;
                                                                    
                                                                    // Log edge tiles (positions near boundaries)
                                                                    bool isEdge = (dx == -radius || dx == radius || dy == -radius || dy == radius);
                                                                    if (tilesRendered < 5 || isEdge)
                                                                    {
                                                                        this.monitor.Log($"Tile at ({tileX},{tileY}) [offset {dx},{dy}]: Index={tile.TileIndex}, Sheet={tilesheetPath}", LogLevel.Info);
                                                                    }
                                                                    
                                                                    // For Stardew, tiles are typically 16x16
                                                                    tileSheetTileWidth = 16;
                                                                    tileSheetTileHeight = 16;
                                                                }
                                                                catch (Exception ex)
                                                                {
                                                                    this.monitor.Log($"Error reading tile size: {ex.Message}", LogLevel.Warn);
                                                                }
                                                                
                                                                // Load tilesheet if needed
                                                                tilesheetLoader.LoadTilesheet(tilesheetPath);
                                                                
                                                                // Get actual tile texture with correct tile size!
                                                                byte[] tileTexture = tilesheetLoader.GetTilePixels(tilesheetPath, tile.TileIndex, tileSheetTileWidth);
                                                                
                                                                if (tileTexture != null)
                                                                {
                                                                    // Render with real texture (use actual tile size)
                                                                    softwareRenderer.RenderFloorTileTextured(worldPos, 0.64f, tileTexture, tileSheetTileWidth);
                                                                }
                                                                else
                                                                {
                                                                    // Fallback to colored squares
                                                                    byte r = (byte)((tile.TileIndex * 37) % 200 + 55);
                                                                    byte g = (byte)((tile.TileIndex * 73) % 200 + 55);
                                                                    byte b = (byte)((tile.TileIndex * 151) % 200 + 55);
                                                                    softwareRenderer.RenderFloorTile(worldPos, 0.64f, r, g, b);
                                                                }
                                                                
                                                                tilesRendered++;
                                                            }
                                                        }
                                                    }
                                                }
                                            }
                                            
                                            if (frameCount % 120 == 0 && eye == 0)
                                            {
                                                int projectedCount = softwareRenderer.GetLastProjectedCount();
                                                int pixelsDrawn = softwareRenderer.GetTotalPixelsDrawn();
                                                string debugInfo = softwareRenderer.GetDebugInfo();
                                                
                                                this.monitor.Log($"Rendered {tilesRendered} tiles, {projectedCount} projected, {pixelsDrawn} pixels drawn", LogLevel.Info);
                                                this.monitor.Log($"First quad: {debugInfo}", LogLevel.Info);
                                            }
                                            
                                            // Don't apply roll correction - let VR compositor handle it naturally
                                            // Counter-rotating causes blur and discomfort
                                            // softwareRenderer.ApplyRollCorrection();
                                        }
                                        
                                        /// <summary>
                                        /// Render 3D world using software rasterization
                                        /// </summary>
                                        private void Render3DWorld()
                                        {
                                            // Initialize software renderer with our pixel buffer
                                            softwareRenderer.Initialize((int)renderWidth, (int)renderHeight, cpuImageData);
                                            
                                            // Clear to sky blue
                                            softwareRenderer.Clear(135, 206, 235);
                                            
                                            // Get camera transform with head tracking
                                            Vector3 cameraPos, lookAt;
                                            
                                            if (hasValidHeadPose)
                                            {
                                                // Convert OpenXR quaternion to yaw/pitch
                                                var quat = currentHeadPose.Orientation;
                                                
                                                // Convert quaternion to Euler angles
                                                // Yaw (Y-axis rotation)
                                                float yaw = (float)Math.Atan2(2.0f * (quat.W * quat.Y + quat.X * quat.Z),
                                                                              1.0f - 2.0f * (quat.Y * quat.Y + quat.X * quat.X));
                                                
                                                // Pitch (X-axis rotation)
                                                float sinp = 2.0f * (quat.W * quat.X - quat.Z * quat.Y);
                                                float pitch;
                                                if (Math.Abs(sinp) >= 1)
                                                    pitch = (float)Math.CopySign(Math.PI / 2, sinp); // Use 90 degrees if out of range
                                                else
                                                    pitch = (float)Math.Asin(sinp);
                                                
                                                // Roll (Z-axis rotation)
                                                float roll = (float)Math.Atan2(2.0f * (quat.W * quat.Z + quat.X * quat.Y),
                                                                               1.0f - 2.0f * (quat.X * quat.X + quat.Z * quat.Z));
                                                
                                                // Get first-person camera with head tracking
                                                (cameraPos, lookAt) = world3D.GetFirstPersonCameraTransform(yaw, pitch, roll);
                                                
                                                if (frameCount % 120 == 0)
                                                    this.monitor.Log($"First-person camera at ({cameraPos.X:F2}, {cameraPos.Y:F2}, {cameraPos.Z:F2}), yaw={yaw:F2}, pitch={pitch:F2}", LogLevel.Info);
                                            }
                                            else
                                            {
                                                // Fallback to bird's eye view
                                                (cameraPos, lookAt) = world3D.GetCameraTransform();
                                            }
                                            
                                            softwareRenderer.SetCamera(cameraPos, lookAt);
                                            
                                            // Render each floor tile
                                            var tiles = world3D.GetFloorVertices();
                                            int tileCount = tiles.Count / 6; // 6 vertices per tile (2 triangles)
                                            
                                            int tilesRendered = 0;
                                            if (frameCount % 120 == 0)
                                                this.monitor.Log($"Attempting to render up to {tileCount} tiles from camera at ({cameraPos.X:F2}, {cameraPos.Y:F2}, {cameraPos.Z:F2}) looking at ({lookAt.X:F2}, {lookAt.Y:F2}, {lookAt.Z:F2})", LogLevel.Info);
                                            
                                            // For now, just render colored rectangles for each tile
                                            // We'll use different colors to distinguish tiles
                                            var floorTiles = new System.Collections.Generic.List<VRWorld3D.FloorTile>();
                                            var location = Game1.currentLocation;
                                            if (location != null)
                                            {
                                                var backLayer = location.Map.GetLayer("Back");
                                                var playerPos = Game1.player.Position;
                                                var playerTile = new Microsoft.Xna.Framework.Point((int)(playerPos.X / 64), (int)(playerPos.Y / 64));
                                                
                                                // Render 20x20 area (10 tiles in each direction)
                                                int radius = 10;
                                                for (int dy = -radius; dy <= radius; dy++)
                                                {
                                                    for (int dx = -radius; dx <= radius; dx++)
                                                    {
                                                        int tileX = playerTile.X + dx;
                                                        int tileY = playerTile.Y + dy;
                                                        
                                                        if (tileX >= 0 && tileY >= 0 && tileX < backLayer.LayerWidth && tileY < backLayer.LayerHeight)
                                                        {
                                                            var tile = backLayer.Tiles[tileX, tileY];
                                                            if (tile != null)
                                                            {
                                                                Vector3 worldPos = new Vector3(tileX * 0.64f, 0.0f, -tileY * 0.64f);
                                                                
                                                                // Use different colors based on tile index for variety
                                                                byte r = (byte)((tile.TileIndex * 37) % 200 + 55);
                                                                byte g = (byte)((tile.TileIndex * 73) % 200 + 55);
                                                                byte b = (byte)((tile.TileIndex * 151) % 200 + 55);
                                                                
                                                                softwareRenderer.RenderFloorTile(worldPos, 0.64f, r, g, b);
                                                                tilesRendered++;
                                                            }
                                                        }
                                                    }
                                                }
                                            }
                                            
                                            if (frameCount % 120 == 0 && tilesRendered > 0)
                                                this.monitor.Log($"Successfully rendered {tilesRendered} tiles", LogLevel.Info);
                                        }
                                        
                                        /// <summary>
                                        /// Render a test pattern (gradient) instead of game content
                                        /// </summary>
                                        private void RenderTestPattern(int eye, uint imageIndex)
                                        {
                                            // Create a simple gradient pattern in CPU memory
                                            for (uint y = 0; y < renderHeight; y++)
                                            {
                                                for (uint x = 0; x < renderWidth; x++)
                                                {
                                                    int idx = (int)((y * renderWidth + x) * 4);
                                                    
                                                    if (idx + 3 < cpuImageData.Length)
                                                    {
                                                        // Create a gradient: Red increases left to right, Green increases top to bottom
                                                        cpuImageData[idx + 0] = (byte)((x * 255) / renderWidth);   // R
                                                        cpuImageData[idx + 1] = (byte)((y * 255) / renderHeight);  // G
                                                        cpuImageData[idx + 2] = (byte)(128);  // B - constant
                                                        cpuImageData[idx + 3] = 255;          // A - opaque
                                                    }
                                                }
                                            }
                                        }
                                        
                                        private bool CaptureGameFramebuffer()
                                        {
                                            try
                                            {
                                                var graphicsDevice = Game1.graphics?.GraphicsDevice;
                                                if (graphicsDevice == null) return false;
                                                
                                                // Get current viewport size
                                                uint width = (uint)graphicsDevice.Viewport.Width;
                                                uint height = (uint)graphicsDevice.Viewport.Height;
                                                
                                                // If game resolution changed, recreate everything
                                                if (width != lastGameWidth || height != lastGameHeight)
                                                {
                                                    this.monitor.Log($"Game resolution changed: {lastGameWidth}x{lastGameHeight} -> {width}x{height}", LogLevel.Info);
                                                    this.monitor.Log("Recreating swapchains and staging buffer...", LogLevel.Info);
                                                    
                                                    // Cleanup old resources
                                                    if (vkStagingBuffer.Handle != 0)
                                                    {
                                                        vk.DestroyBuffer(vkDevice, vkStagingBuffer, null);
                                                        vkStagingBuffer = default;
                                                    }
                                                    if (vkStagingMemory.Handle != 0)
                                                    {
                                                        vk.FreeMemory(vkDevice, vkStagingMemory, null);
                                                        vkStagingMemory = default;
                                                    }
                                                    
                                                    // Destroy old swapchains
                                                    for (int i = 0; i < xrSwapchains.Length; i++)
                                                    {
                                                        if (xrSwapchains[i].Handle != 0)
                                                        {
                                                            xr.DestroySwapchain(xrSwapchains[i]);
                                                            xrSwapchains[i] = default;
                                                        }
                                                    }
                                                    
                                                    // Update render size
                                                    renderWidth = width;
                                                    renderHeight = height;
                                                    lastGameWidth = width;
                                                    lastGameHeight = height;
                                                    
                                                    // Recreate swapchains with new size
                                                    if (!CreateSwapchains())
                                                    {
                                                        this.monitor.Log("Failed to recreate swapchains!", LogLevel.Error);
                                                        return false;
                                                    }
                                                    
                                                    // Recreate staging buffer with new size
                                                    if (!CreateStagingBuffer())
                                                    {
                                                        this.monitor.Log("Failed to recreate staging buffer!", LogLevel.Error);
                                                        return false;
                                                    }
                                                    
                                                    this.monitor.Log($"✓ Recreated resources for {width}x{height}", LogLevel.Info);
                                                }
                                                
                                                if (frameCount % 120 == 0)
                                                    this.monitor.Log($"Capturing: game={width}x{height}, render={renderWidth}x{renderHeight}, buffer={cpuImageData.Length} bytes", LogLevel.Info);
                                                
                                                // Create a Color array to hold the backbuffer data
                                                Color[] backbufferData = new Color[width * height];
                                                
                                                // Read the backbuffer
                                                graphicsDevice.GetBackBufferData(backbufferData);
                                                
                                                // Convert Color[] to byte[] (RGBA) and flip vertically
                                                for (int y = 0; y < height; y++)
                                                {
                                                    for (int x = 0; x < width; x++)
                                                    {
                                                        // Flip Y coordinate for Vulkan
                                                        int srcY = (int)height - 1 - y;
                                                        int srcIdx = srcY * (int)width + x;
                                                        int dstIdx = (y * (int)width + x) * 4;
                                                        
                                                        if (srcIdx >= backbufferData.Length || dstIdx + 3 >= cpuImageData.Length)
                                                        {
                                                            this.monitor.Log($"ERROR: Out of bounds! src={srcIdx}/{backbufferData.Length}, dst={dstIdx}/{cpuImageData.Length}", LogLevel.Error);
                                                            return false;
                                                        }
                                                        
                                                        // Swap R and B channels (BGR vs RGB difference)
                                                        cpuImageData[dstIdx + 0] = backbufferData[srcIdx].B;
                                                        cpuImageData[dstIdx + 1] = backbufferData[srcIdx].G;
                                                        cpuImageData[dstIdx + 2] = backbufferData[srcIdx].R;
                                                        cpuImageData[dstIdx + 3] = backbufferData[srcIdx].A;
                                                    }
                                                }
                                                
                                                return true;
                                            }
                                            catch (Exception ex)
                                            {
                                                this.monitor.Log($"Failed to capture framebuffer: {ex.Message}", LogLevel.Error);
                                                return false;
                                            }
                                        }
                                
                                        public void ComposeVRFrame(SpriteBatch spriteBatch)
                                        {
                                            if (!IsVRActive || !isInitialized) return;
                                
                                            frameCount++;
                                
                                            // Always poll for state changes
                                            UpdateTracking();
                                
                                            // Allow rendering if session is running (even if state is still Ready)
                                            if (!sessionRunning)
                                            {
                                                if (frameCount % 120 == 0)
                                                    this.monitor.Log($"Session not running yet: {sessionState}", LogLevel.Info);
                                                return;
                                            }
                                
                                            try
                                            {
                                                // Wait for the next frame
                                                var frameWaitInfo = new FrameWaitInfo
                                                {
                                                    Type = StructureType.FrameWaitInfo
                                                };
                                
                                                var frameState = new FrameState
                                                {
                                                    Type = StructureType.FrameState
                                                };
                                
                                                Result result = xr.WaitFrame(xrSession, in frameWaitInfo, ref frameState);
                                                if (result != Result.Success)
                                                {
                                                    if (frameCount % 60 == 0)
                                                        this.monitor.Log($"WaitFrame failed: {result}", LogLevel.Warn);
                                                    return;
                                                }
                                
                                                // Begin frame
                                                var frameBeginInfo = new FrameBeginInfo
                                                {
                                                    Type = StructureType.FrameBeginInfo
                                                };
                                
                                                result = xr.BeginFrame(xrSession, in frameBeginInfo);
                                                if (result != Result.Success)
                                                {
                                                    if (frameCount % 60 == 0)
                                                        this.monitor.Log($"BeginFrame failed: {result}", LogLevel.Warn);
                                                    return;
                                                }
                                
                                                // Only render if frame should be rendered
                                                uint layerCount = 0;
                                                CompositionLayerBaseHeader* layerPtr = null;
                                                
                                                if (frameCount % 120 == 0)
                                                    this.monitor.Log($"ShouldRender: {frameState.ShouldRender}", LogLevel.Info);
                                                
                                                if (frameState.ShouldRender > 0)
                                                {
                                                    // Locate views
                                                    var viewLocateInfo = new ViewLocateInfo
                                                    {
                                                        Type = StructureType.ViewLocateInfo,
                                                        ViewConfigurationType = ViewConfigurationType.PrimaryStereo,
                                                        DisplayTime = frameState.PredictedDisplayTime,
                                                        Space = xrSpace
                                                    };
                                
                                                    var viewState = new ViewState
                                                    {
                                                        Type = StructureType.ViewState
                                                    };
                                
                                                    uint viewCountOutput = 0;
                                                    var views = stackalloc View[2];
                                                    views[0].Type = StructureType.View;
                                                    views[1].Type = StructureType.View;
                                
                                                    result = xr.LocateView(xrSession, in viewLocateInfo, ref viewState, 2, &viewCountOutput, views);
                                                    
                                                    if (frameCount % 120 == 0)
                                                    {
                                                        this.monitor.Log($"LocateViews result: {result}, viewCount: {viewCountOutput}", LogLevel.Info);
                                                        if (result == Result.Success && viewCountOutput > 0)
                                                        {
                                                            this.monitor.Log($"  Left Eye FOV: angleLeft={views[0].Fov.AngleLeft}, angleRight={views[0].Fov.AngleRight}, angleUp={views[0].Fov.AngleUp}, angleDown={views[0].Fov.AngleDown}", LogLevel.Info);
                                                            this.monitor.Log($"  Left Eye Pos: X={views[0].Pose.Position.X}, Y={views[0].Pose.Position.Y}, Z={views[0].Pose.Position.Z}", LogLevel.Info);
                                                        }
                                                    }
                                                    
                                                    // Store head pose for camera tracking (use left eye as reference)
                                                    if (result == Result.Success && viewCountOutput > 0)
                                                    {
                                                        currentHeadPose = views[0].Pose;
                                                        hasValidHeadPose = true;
                                                    }
                                                    
                                                    if (result == Result.Success)
                                                    {
                                                        // For quad layer: render ONCE (not per-eye)
                                                        if (render3DMode)
                                                        {
                                                            Render3DWorldForEye(0); // Render from eye 0 perspective
                                                        }
                                                        else
                                                        {
                                                            bool captureSuccess = CaptureGameFramebuffer();
                                                            if (!captureSuccess && frameCount % 60 == 0)
                                                            {
                                                                this.monitor.Log("Failed to capture framebuffer", LogLevel.Warn);
                                                            }
                                                        }
                                                        
                                                        // Only use first swapchain for quad layer
                                                        int eye = 0;
                                                        
                                                        // Acquire swapchain image
                                                        var acquireInfo = new SwapchainImageAcquireInfo
                                                        {
                                                            Type = StructureType.SwapchainImageAcquireInfo
                                                        };
                                
                                                        uint imageIndex = 0;
                                                        result = xr.AcquireSwapchainImage(xrSwapchains[eye], in acquireInfo, &imageIndex);
                                                        
                                                        if (frameCount % 120 == 0)
                                                            this.monitor.Log($"AcquireSwapchainImage: {result}, index: {imageIndex}", LogLevel.Info);
                                                        
                                                        if (result == Result.Success)
                                                        {
                                                            // Wait for swapchain image
                                                            var waitInfo = new SwapchainImageWaitInfo
                                                            {
                                                                Type = StructureType.SwapchainImageWaitInfo,
                                                                Timeout = long.MaxValue
                                                            };
                                
                                                            xr.WaitSwapchainImage(xrSwapchains[eye], in waitInfo);
                                
                                                            // Render the content to the swapchain image!
                                                            var vkImage = swapchainImages[eye][(int)imageIndex];
                                                            
                                                            // Begin command buffer
                                                            var beginInfo = new Silk.NET.Vulkan.CommandBufferBeginInfo
                                                            {
                                                                SType = Silk.NET.Vulkan.StructureType.CommandBufferBeginInfo,
                                                                Flags = Silk.NET.Vulkan.CommandBufferUsageFlags.OneTimeSubmitBit
                                                            };
                                                            
                                                            vk.BeginCommandBuffer(vkCommandBuffer, in beginInfo);
                                                            
                                                            // Upload game data to staging buffer
                                                            void* mappedMemory;
                                                            vk.MapMemory(vkDevice, vkStagingMemory, 0, (ulong)cpuImageData.Length, 0, &mappedMemory);
                                                            fixed (byte* dataPtr = cpuImageData)
                                                            {
                                                                Buffer.MemoryCopy(dataPtr, mappedMemory, cpuImageData.Length, cpuImageData.Length);
                                                            }
                                                            vk.UnmapMemory(vkDevice, vkStagingMemory);
                                                            
                                                            // Transition image to TRANSFER_DST
                                                            var barrier = new Silk.NET.Vulkan.ImageMemoryBarrier
                                                            {
                                                                SType = Silk.NET.Vulkan.StructureType.ImageMemoryBarrier,
                                                                SrcAccessMask = 0,
                                                                DstAccessMask = Silk.NET.Vulkan.AccessFlags.TransferWriteBit,
                                                                OldLayout = Silk.NET.Vulkan.ImageLayout.Undefined,
                                                                NewLayout = Silk.NET.Vulkan.ImageLayout.TransferDstOptimal,
                                                                SrcQueueFamilyIndex = Silk.NET.Vulkan.Vk.QueueFamilyIgnored,
                                                                DstQueueFamilyIndex = Silk.NET.Vulkan.Vk.QueueFamilyIgnored,
                                                                Image = vkImage,
                                                                SubresourceRange = new Silk.NET.Vulkan.ImageSubresourceRange
                                                                {
                                                                    AspectMask = Silk.NET.Vulkan.ImageAspectFlags.ColorBit,
                                                                    BaseMipLevel = 0,
                                                                    LevelCount = 1,
                                                                    BaseArrayLayer = 0,
                                                                    LayerCount = 1
                                                                }
                                                            };
                                                            
                                                            vk.CmdPipelineBarrier(
                                                                vkCommandBuffer,
                                                                Silk.NET.Vulkan.PipelineStageFlags.TopOfPipeBit,
                                                                Silk.NET.Vulkan.PipelineStageFlags.TransferBit,
                                                                0, 0, null, 0, null, 1, &barrier
                                                            );
                                                            
                                                            // Copy from staging buffer to image (same for both eyes)
                                                            var bufferImageCopy = new Silk.NET.Vulkan.BufferImageCopy
                                                            {
                                                                BufferOffset = 0,
                                                                BufferRowLength = renderWidth,
                                                                BufferImageHeight = renderHeight,
                                                                ImageSubresource = new Silk.NET.Vulkan.ImageSubresourceLayers
                                                                {
                                                                    AspectMask = Silk.NET.Vulkan.ImageAspectFlags.ColorBit,
                                                                    MipLevel = 0,
                                                                    BaseArrayLayer = 0,
                                                                    LayerCount = 1
                                                                },
                                                                ImageOffset = new Silk.NET.Vulkan.Offset3D { X = 0, Y = 0, Z = 0 },
                                                                ImageExtent = new Silk.NET.Vulkan.Extent3D 
                                                                { 
                                                                    Width = renderWidth, 
                                                                    Height = renderHeight, 
                                                                    Depth = 1 
                                                                }
                                                            };
                                                            
                                                            vk.CmdCopyBufferToImage(
                                                                vkCommandBuffer,
                                                                vkStagingBuffer,
                                                                vkImage,
                                                                Silk.NET.Vulkan.ImageLayout.TransferDstOptimal,
                                                                1,
                                                                &bufferImageCopy
                                                            );
                                                            
                                                            // Transition image to COLOR_ATTACHMENT
                                                            barrier.SrcAccessMask = Silk.NET.Vulkan.AccessFlags.TransferWriteBit;
                                                            barrier.DstAccessMask = Silk.NET.Vulkan.AccessFlags.ColorAttachmentReadBit;
                                                            barrier.OldLayout = Silk.NET.Vulkan.ImageLayout.TransferDstOptimal;
                                                            barrier.NewLayout = Silk.NET.Vulkan.ImageLayout.ColorAttachmentOptimal;
                                                            
                                                            vk.CmdPipelineBarrier(
                                                                vkCommandBuffer,
                                                                Silk.NET.Vulkan.PipelineStageFlags.TransferBit,
                                                                Silk.NET.Vulkan.PipelineStageFlags.ColorAttachmentOutputBit,
                                                                0, 0, null, 0, null, 1, &barrier
                                                            );
                                                            
                                                            vk.EndCommandBuffer(vkCommandBuffer);
                                                            
                                                            // Submit command buffer
                                                            fixed (Silk.NET.Vulkan.CommandBuffer* cmdBufPtr = &vkCommandBuffer)
                                                            {
                                                                var submitInfo = new Silk.NET.Vulkan.SubmitInfo
                                                                {
                                                                    SType = Silk.NET.Vulkan.StructureType.SubmitInfo,
                                                                    CommandBufferCount = 1,
                                                                    PCommandBuffers = cmdBufPtr
                                                                };
                                                                
                                                                vk.QueueSubmit(vkQueue, 1, &submitInfo, default);
                                                            }
                                                            vk.QueueWaitIdle(vkQueue);
                                
                                                            // Release swapchain image
                                                            var releaseInfo = new SwapchainImageReleaseInfo
                                                            {
                                                                Type = StructureType.SwapchainImageReleaseInfo
                                                            };
                                
                                                            xr.ReleaseSwapchainImage(xrSwapchains[eye], in releaseInfo);
                                                        }
                                                        
                                                        // Create a QUAD layer positioned at the player's feet showing the floor
                                                        // This is rendered to world space, not eye space
                                                        var graphicsDevice = Game1.graphics?.GraphicsDevice;
                                                        
                                                        // Calculate aspect ratio of rendered image
                                                        float aspectRatio = (float)renderWidth / (float)renderHeight;
                                                        float quadHeight = 10.0f; // 10 meters (more reasonable)
                                                        float quadWidth = quadHeight * aspectRatio; // Match aspect ratio
                                                        
                                                        if (frameCount % 120 == 0)
                                                            this.monitor.Log($"Quad: {quadWidth:F1}m x {quadHeight:F1}m (aspect {aspectRatio:F2})", LogLevel.Info);
                                                        
                                                        var quadLayer = new CompositionLayerQuad
                                                        {
                                                            Type = StructureType.CompositionLayerQuad,
                                                            LayerFlags = CompositionLayerFlags.BlendTextureSourceAlphaBit,
                                                            Space = xrSpace,
                                                            EyeVisibility = EyeVisibility.Both,
                                                            SubImage = new SwapchainSubImage
                                                            {
                                                                Swapchain = xrSwapchains[0], // Use first swapchain for both eyes
                                                                ImageRect = new Rect2Di
                                                                {
                                                                    Offset = new Offset2Di { X = 0, Y = 0 },
                                                                    Extent = new Extent2Di { Width = (int)renderWidth, Height = (int)renderHeight }
                                                                },
                                                                ImageArrayIndex = 0
                                                            },
                                                            Pose = new Posef
                                                            {
                                                                // Rotate to lie flat, facing UP
                                                                Orientation = new Quaternionf { X = -0.7071f, Y = 0, Z = 0, W = 0.7071f },
                                                                Position = new Vector3f 
                                                                { 
                                                                    X = 0,      // Centered on player
                                                                    Y = -1.6f,  // BELOW eye level (at feet)
                                                                    Z = 0       // Centered forward/back
                                                                }
                                                            },
                                                            Size = new Extent2Df { Width = quadWidth, Height = quadHeight }
                                                        };
                                
                                                        layerPtr = (CompositionLayerBaseHeader*)&quadLayer;
                                                        layerCount = 1;
                                                    }
                                                }
                                                else
                                                {
                                                    if (frameCount % 120 == 0)
                                                        this.monitor.Log("Not rendering - ShouldRender is false", LogLevel.Info);
                                                }
                                
                                                // End frame
                                                var frameEndInfo = new FrameEndInfo
                                                {
                                                    Type = StructureType.FrameEndInfo,
                                                    DisplayTime = frameState.PredictedDisplayTime,
                                                    EnvironmentBlendMode = EnvironmentBlendMode.Opaque,
                                                    LayerCount = layerCount,
                                                    Layers = (CompositionLayerBaseHeader**)&layerPtr
                                                };
                                
                                                result = xr.EndFrame(xrSession, in frameEndInfo);
                                                if (result != Result.Success)
                                                {
                                                    if (frameCount % 60 == 0)
                                                        this.monitor.Log($"EndFrame failed: {result}", LogLevel.Warn);
                                                    return;
                                                }
                                                else if (frameCount % 120 == 0)
                                                {
                                                    this.monitor.Log($"Frame {frameCount} completed successfully", LogLevel.Info);
                                                }
                                
                                                if (frameCount % 120 == 0)
                                                {
                                                    this.monitor.Log($"Frame {frameCount} - Rendering at {sessionState}", LogLevel.Info);
                                                }
                                            }
                                            catch (Exception ex)
                                            {
                                                if (frameCount % 60 == 0)
                                                    this.monitor.Log($"Frame error: {ex.Message}", LogLevel.Error);
                                            }
                                        }
                                
                                        public void ToggleVR()
                                        {
                                            IsVRActive = !IsVRActive;
                                            if (IsVRActive && !isInitialized) Initialize();
                                        }
                                
                                        public void Dispose()
                                        {
                                            this.monitor.Log("Cleaning up OpenXR + Vulkan...", LogLevel.Info);
                                
                                            try
                                            {
                                                if (xrSpace.Handle != 0)
                                                    xr.DestroySpace(xrSpace);
                                
                                                if (xrSession.Handle != 0)
                                                    xr.DestroySession(xrSession);
                                
                                                if (xrInstance.Handle != 0)
                                                    xr.DestroyInstance(xrInstance);
                                
                                                if (vkDevice.Handle != 0)
                                                    vk.DestroyDevice(vkDevice, null);
                                
                                                if (vkInstance.Handle != 0)
                                                    vk.DestroyInstance(vkInstance, null);
                                            }
                                            catch (Exception ex)
                                            {
                                                this.monitor.Log($"Cleanup error: {ex.Message}", LogLevel.Error);
                                            }
                                        }
                                    }
                                }
            {
                this.monitor.Log($"Cleanup error: {ex.Message}", LogLevel.Error);
            }
        }
    }
}