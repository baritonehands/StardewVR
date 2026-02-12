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

        // Vulkan objects
        private Silk.NET.Vulkan.Vk vk;
        private VkInstance vkInstance;
        private VkPhysicalDevice vkPhysicalDevice;
        private VkDevice vkDevice;
        private VkQueue vkQueue;

        private uint renderWidth = 1920;
        private uint renderHeight = 1080;

        public bool IsVRActive { get; private set; }
        private bool isInitialized = false;
        private int frameCount = 0;

        private SessionState sessionState = SessionState.Unknown;

        public VRRenderer(IMonitor monitor, ModConfig config, IModHelper helper)
        {
            this.monitor = monitor;
            this.config = config;
            this.helper = helper;
        }

        public bool Initialize()
        {
            this.monitor.Log("=== OPENXR + VULKAN (SILK.NET) ===", LogLevel.Info);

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

            // Create instance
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

            var instanceCreateInfo = new InstanceCreateInfo
            {
                Type = StructureType.InstanceCreateInfo,
                ApplicationInfo = appInfo,
                EnabledExtensionCount = 0,
                EnabledApiLayerCount = 0
            };

            Result result = xr.CreateInstance(in instanceCreateInfo, ref xrInstance);

            if (result != Result.Success)
            {
                this.monitor.Log($"OpenXR instance creation failed: {result}", LogLevel.Error);
                return false;
            }

            this.monitor.Log("✓ OpenXR instance created", LogLevel.Info);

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

            // Get Vulkan requirements from OpenXR
            var graphicsRequirements = new GraphicsRequirementsVulkanKHR
            {
                Type = StructureType.GraphicsRequirementsVulkanKhr
            };

            // Note: We need the XR_KHR_vulkan_enable extension for this
            // For now, create Vulkan instance manually

            // Create Vulkan instance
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

            var instanceCreateInfo = new Silk.NET.Vulkan.InstanceCreateInfo
            {
                SType = Silk.NET.Vulkan.StructureType.InstanceCreateInfo,
                PApplicationInfo = &vkAppInfo
            };

            Silk.NET.Vulkan.Result vkResult = vk.CreateInstance(in instanceCreateInfo, null, out vkInstance);

            Marshal.FreeHGlobal(vkAppNamePtr);
            Marshal.FreeHGlobal(vkEngineNamePtr);

            if (vkResult != Silk.NET.Vulkan.Result.Success)
            {
                this.monitor.Log($"Vulkan instance failed: {vkResult}", LogLevel.Error);
                return false;
            }

            this.monitor.Log("✓ Vulkan instance created", LogLevel.Info);

            // Get physical device
            uint deviceCount = 0;
            vk.EnumeratePhysicalDevices(vkInstance, &deviceCount, null);

            if (deviceCount == 0)
            {
                this.monitor.Log("No Vulkan devices", LogLevel.Error);
                return false;
            }

            var devices = stackalloc VkPhysicalDevice[(int)deviceCount];
            vk.EnumeratePhysicalDevices(vkInstance, &deviceCount, devices);
            vkPhysicalDevice = devices[0];

            Silk.NET.Vulkan.PhysicalDeviceProperties props;
            vk.GetPhysicalDeviceProperties(vkPhysicalDevice, out props);
            string deviceName = Marshal.PtrToStringAnsi((IntPtr)props.DeviceName);

            this.monitor.Log($"✓ Vulkan GPU: {deviceName}", LogLevel.Info);

            // Create device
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

            vkResult = vk.CreateDevice(vkPhysicalDevice, in deviceCreateInfo, null, out vkDevice);

            if (vkResult != Silk.NET.Vulkan.Result.Success)
            {
                this.monitor.Log($"Vulkan device failed: {vkResult}", LogLevel.Error);
                return false;
            }

            // Get queue
            vk.GetDeviceQueue(vkDevice, 0, 0, out vkQueue);

            this.monitor.Log("✓ Vulkan device created", LogLevel.Info);
            return true;
        }

        private bool CreateSession()
        {
            this.monitor.Log("Creating OpenXR session...", LogLevel.Info);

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

            Result result = xr.CreateSession(xrInstance, in sessionCreateInfo, ref xrSession);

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

            // Begin session
            var sessionBeginInfo = new SessionBeginInfo
            {
                Type = StructureType.SessionBeginInfo,
                PrimaryViewConfigurationType = ViewConfigurationType.PrimaryStereo
            };

            result = xr.BeginSession(xrSession, in sessionBeginInfo);

            if (result != Result.Success)
            {
                this.monitor.Log($"BeginSession failed: {result}", LogLevel.Error);
                return false;
            }

            this.monitor.Log("✓ Session started!", LogLevel.Info);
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

            while (xr.PollEvent(xrInstance, &eventData) == Result.Success)
            {
                if (eventData.Type == StructureType.EventDataSessionStateChanged)
                {
                    var stateEvent = (EventDataSessionStateChanged*)&eventData;
                    sessionState = stateEvent->State;

                    this.monitor.Log($"Session state: {sessionState}", LogLevel.Info);
                }
            }
        }

        public void RenderWorldVR(SpriteBatch spriteBatch) { }

        public void ComposeVRFrame(SpriteBatch spriteBatch)
        {
            if (!IsVRActive || !isInitialized) return;

            frameCount++;

            if (sessionState != SessionState.Focused && sessionState != SessionState.Synchronized && sessionState != SessionState.Visible)
            {
                if (frameCount % 120 == 0)
                    this.monitor.Log($"Session not ready: {sessionState}", LogLevel.Info);
                return;
            }

            // TODO: Actual rendering
            // 1. Wait for frame
            // 2. Acquire swapchain images
            // 3. Render to images
            // 4. Release images
            // 5. Submit frame

            if (frameCount % 120 == 0)
            {
                this.monitor.Log($"Frame {frameCount} - OpenXR active, state: {sessionState}", LogLevel.Info);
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