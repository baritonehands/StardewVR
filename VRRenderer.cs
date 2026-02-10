using System;
using System.Runtime.InteropServices;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using StardewModdingAPI;
using StardewValley;
using Valve.VR;
using Vulkan;

namespace StardewVR
{
    public class VRRenderer : IDisposable
    {
        private readonly IMonitor monitor;
        private readonly ModConfig config;

        private CVRSystem vrSystem;
        private Texture_t leftEyeTexture;
        private Texture_t rightEyeTexture;

        // Vulkan resources
        private Instance vkInstance;
        private PhysicalDevice vkPhysicalDevice;
        private Device vkDevice;
        private Image vkLeftImage;
        private Image vkRightImage;
        private DeviceMemory vkLeftMemory;
        private DeviceMemory vkRightMemory;

        private RenderTarget2D captureTarget;

        public bool IsVRActive { get; private set; }

        private TrackedDevicePose_t[] poses = new TrackedDevicePose_t[OpenVR.k_unMaxTrackedDeviceCount];

        private uint renderWidth;
        private uint renderHeight;

        private bool isInitialized = false;
        private int frameCount = 0;

        public VRRenderer(IMonitor monitor, ModConfig config)
        {
            this.monitor = monitor;
            this.config = config;
        }

        public bool Initialize()
        {
            this.monitor.Log("=== VR Initialization (Vulkan Mode) ===", LogLevel.Info);

            try
            {
                EVRInitError error = EVRInitError.None;
                this.vrSystem = OpenVR.Init(ref error, EVRApplicationType.VRApplication_Scene);

                if (error != EVRInitError.None || this.vrSystem == null)
                {
                    this.monitor.Log($"OpenVR failed: {error}", LogLevel.Error);
                    return false;
                }

                this.vrSystem.GetRecommendedRenderTargetSize(ref renderWidth, ref renderHeight);
                this.monitor.Log($"VR size: {renderWidth}x{renderHeight}", LogLevel.Info);

                if (OpenVR.Compositor == null)
                {
                    this.monitor.Log("No compositor!", LogLevel.Error);
                    return false;
                }

                // Initialize Vulkan
                InitializeVulkan();

                // Initialize capture
                InitializeCapture();

                this.isInitialized = true;
                this.IsVRActive = true;
                this.monitor.Log("✓ VR READY (Vulkan)!", LogLevel.Info);
                return true;
            }
            catch (Exception ex)
            {
                this.monitor.Log($"Init error: {ex.Message}", LogLevel.Error);
                this.monitor.Log($"Stack: {ex.StackTrace}", LogLevel.Error);
                return false;
            }
        }

        private void InitializeVulkan()
        {
            this.monitor.Log("Initializing Vulkan...", LogLevel.Info);

            try
            {
                // Create Vulkan instance
                var appInfo = new ApplicationInfo
                {
                    ApplicationName = "StardewVR",
                    ApplicationVersion = 1,
                    EngineName = "StardewVR",
                    EngineVersion = 1,
                    ApiVersion = Vulkan.Version.Make(1, 0, 0)
                };

                var instanceCreateInfo = new InstanceCreateInfo
                {
                    ApplicationInfo = appInfo,
                    EnabledExtensionNames = new string[0],
                    EnabledLayerNames = new string[0]
                };

                vkInstance = new Instance(instanceCreateInfo);
                this.monitor.Log("✓ Vulkan instance created", LogLevel.Info);

                // Get physical device
                var physicalDevices = vkInstance.EnumeratePhysicalDevices();
                if (physicalDevices.Length == 0)
                {
                    throw new Exception("No Vulkan physical devices found!");
                }

                vkPhysicalDevice = physicalDevices[0];
                this.monitor.Log($"✓ Using GPU: {vkPhysicalDevice.GetProperties().DeviceName}", LogLevel.Info);

                // Create logical device
                var queueCreateInfo = new DeviceQueueCreateInfo
                {
                    QueueFamilyIndex = 0,
                    QueuePriorities = new float[] { 1.0f }
                };

                var deviceCreateInfo = new DeviceCreateInfo
                {
                    QueueCreateInfos = new DeviceQueueCreateInfo[] { queueCreateInfo },
                    EnabledExtensionNames = new string[0],
                    EnabledLayerNames = new string[0]
                };

                vkDevice = vkPhysicalDevice.CreateDevice(deviceCreateInfo);
                this.monitor.Log("✓ Vulkan device created", LogLevel.Info);

                // Create images for VR
                CreateVulkanImages();

            }
            catch (Exception ex)
            {
                this.monitor.Log($"Vulkan init failed: {ex.Message}", LogLevel.Error);
                throw;
            }
        }

        private void CreateVulkanImages()
        {
            // Create image for left eye
            var imageCreateInfo = new ImageCreateInfo
            {
                ImageType = ImageType.Image2D,
                Format = Format.B8G8R8A8Unorm,
                Extent = new Extent3D { Width = renderWidth, Height = renderHeight, Depth = 1 },
                MipLevels = 1,
                ArrayLayers = 1,
                Samples = SampleCountFlags.Count1,
                Tiling = ImageTiling.Linear,
                Usage = ImageUsageFlags.TransferDst | ImageUsageFlags.Sampled,
                SharingMode = SharingMode.Exclusive,
                InitialLayout = ImageLayout.Undefined
            };

            vkLeftImage = vkDevice.CreateImage(imageCreateInfo);
            vkRightImage = vkDevice.CreateImage(imageCreateInfo);

            this.monitor.Log("✓ Vulkan images created", LogLevel.Info);

            // Allocate memory for images - use Device methods
            var leftMemReq = vkDevice.GetImageMemoryRequirements(vkLeftImage);
            var rightMemReq = vkDevice.GetImageMemoryRequirements(vkRightImage);

            uint memoryTypeIndex = FindMemoryType(leftMemReq.MemoryTypeBits,
                MemoryPropertyFlags.HostVisible | MemoryPropertyFlags.HostCoherent);

            var allocInfo = new MemoryAllocateInfo
            {
                AllocationSize = leftMemReq.Size,
                MemoryTypeIndex = memoryTypeIndex
            };

            vkLeftMemory = vkDevice.AllocateMemory(allocInfo);
            vkDevice.BindImageMemory(vkLeftImage, vkLeftMemory, 0);

            allocInfo.AllocationSize = rightMemReq.Size;
            vkRightMemory = vkDevice.AllocateMemory(allocInfo);
            vkDevice.BindImageMemory(vkRightImage, vkRightMemory, 0);

            this.monitor.Log("✓ Vulkan memory allocated", LogLevel.Info);

            // Get image handles using reflection (VulkanSharp stores handle internally)
            var handleField = typeof(Image).GetField("m", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            IntPtr leftHandle = IntPtr.Zero;
            IntPtr rightHandle = IntPtr.Zero;

            if (handleField != null)
            {
                leftHandle = new IntPtr((long)(ulong)handleField.GetValue(vkLeftImage));
                rightHandle = new IntPtr((long)(ulong)handleField.GetValue(vkRightImage));
                this.monitor.Log($"Got handles via reflection", LogLevel.Info);
            }
            else
            {
                this.monitor.Log($"WARNING: Could not get image handles!", LogLevel.Warn);
            }

            // Setup OpenVR texture structs
            this.leftEyeTexture = new Texture_t
            {
                handle = leftHandle,
                eType = ETextureType.Vulkan,
                eColorSpace = EColorSpace.Gamma
            };

            this.rightEyeTexture = new Texture_t
            {
                handle = rightHandle,
                eType = ETextureType.Vulkan,
                eColorSpace = EColorSpace.Gamma
            };

            this.monitor.Log($"✓ Vulkan textures ready for OpenVR", LogLevel.Info);
            this.monitor.Log($"  Type: Vulkan", LogLevel.Info);
            this.monitor.Log($"  Left handle: {leftHandle}", LogLevel.Info);
            this.monitor.Log($"  Right handle: {rightHandle}", LogLevel.Info);
        }

        private uint FindMemoryType(uint typeFilter, MemoryPropertyFlags properties)
        {
            var memProperties = vkPhysicalDevice.GetMemoryProperties();

            for (uint i = 0; i < memProperties.MemoryTypes.Length; i++)
            {
                if ((typeFilter & (1u << (int)i)) != 0 &&
                    (memProperties.MemoryTypes[i].PropertyFlags & properties) == properties)
                {
                    return i;
                }
            }

            throw new Exception("Failed to find suitable memory type!");
        }

        private void InitializeCapture()
        {
            var gd = Game1.graphics.GraphicsDevice;
            int width = gd.PresentationParameters.BackBufferWidth;
            int height = gd.PresentationParameters.BackBufferHeight;

            this.captureTarget = new RenderTarget2D(gd, width, height, false, SurfaceFormat.Color, DepthFormat.None);
            this.monitor.Log($"Capture: {width}x{height}", LogLevel.Info);
        }

        public void UpdateTracking()
        {
            if (IsVRActive && isInitialized)
            {
                try { OpenVR.Compositor?.WaitGetPoses(poses, new TrackedDevicePose_t[0]); } catch { }
            }
        }

        public void RenderWorldVR(SpriteBatch spriteBatch) { }

        public void ComposeVRFrame(SpriteBatch spriteBatch)
        {
            if (!IsVRActive || !isInitialized) return;

            frameCount++;

            try
            {
                // For now, just render solid colors to test
                WriteTestColorsToVulkan();
                Submit();
            }
            catch (Exception ex)
            {
                if (frameCount % 60 == 0)
                    this.monitor.Log($"Error: {ex.Message}", LogLevel.Error);
            }
        }

        private void WriteTestColorsToVulkan()
        {
            try
            {
                // Create solid color buffers
                byte[] redData = CreateSolidColor((int)renderWidth, (int)renderHeight, 0, 0, 255, 255);
                byte[] greenData = CreateSolidColor((int)renderWidth, (int)renderHeight, 0, 255, 0, 255);

                // Map and write to Vulkan memory
                WriteToVulkanImage(vkLeftMemory, redData);
                WriteToVulkanImage(vkRightMemory, greenData);
            }
            catch (Exception ex)
            {
                if (frameCount % 60 == 0)
                    this.monitor.Log($"Write error: {ex.Message}", LogLevel.Error);
            }
        }

        private byte[] CreateSolidColor(int width, int height, byte r, byte g, byte b, byte a)
        {
            byte[] data = new byte[width * height * 4];
            for (int i = 0; i < width * height; i++)
            {
                data[i * 4 + 0] = b; // BGRA
                data[i * 4 + 1] = g;
                data[i * 4 + 2] = r;
                data[i * 4 + 3] = a;
            }
            return data;
        }

        private void WriteToVulkanImage(DeviceMemory memory, byte[] data)
        {
            IntPtr mappedPtr = vkDevice.MapMemory(memory, 0, (ulong)data.Length, 0);
            Marshal.Copy(data, 0, mappedPtr, data.Length);
            vkDevice.UnmapMemory(memory);
        }

        private void Submit()
        {
            var bounds = new VRTextureBounds_t { uMin = 0, uMax = 1, vMin = 0, vMax = 1 };

            EVRCompositorError le = OpenVR.Compositor.Submit(EVREye.Eye_Left, ref leftEyeTexture, ref bounds, EVRSubmitFlags.Submit_Default);
            EVRCompositorError re = OpenVR.Compositor.Submit(EVREye.Eye_Right, ref rightEyeTexture, ref bounds, EVRSubmitFlags.Submit_Default);

            if (frameCount == 1 || frameCount % 120 == 0)
            {
                this.monitor.Log("======================", LogLevel.Info);
                this.monitor.Log($"Frame {frameCount} (VULKAN)", LogLevel.Info);
                this.monitor.Log($"Submit: L={le} R={re}", LogLevel.Info);
                this.monitor.Log($"Expected: RED (left), GREEN (right)", LogLevel.Info);

                if (le == EVRCompositorError.None && re == EVRCompositorError.None)
                {
                    this.monitor.Log("✓✓✓ SUCCESS! VULKAN WORKS! ✓✓✓", LogLevel.Info);
                }
                else
                {
                    this.monitor.Log($"Error: {le}", LogLevel.Error);
                }
                this.monitor.Log("======================", LogLevel.Info);
            }
        }

        public void ToggleVR()
        {
            IsVRActive = !IsVRActive;
            if (IsVRActive && !isInitialized) Initialize();
        }

        public void Dispose()
        {
            captureTarget?.Dispose();

            try
            {
                if (vkDevice != null)
                {
                    // Just try to free everything - Vulkan handles invalid calls gracefully
                    try { vkDevice.FreeMemory(vkLeftMemory); } catch { }
                    try { vkDevice.FreeMemory(vkRightMemory); } catch { }
                    try { vkDevice.DestroyImage(vkLeftImage); } catch { }
                    try { vkDevice.DestroyImage(vkRightImage); } catch { }

                    vkDevice.Destroy();
                }

                vkInstance?.Destroy();
            }
            catch (Exception ex)
            {
                // Ignore cleanup errors
            }

            if (vrSystem != null) { OpenVR.Shutdown(); vrSystem = null; }
        }
    }
}