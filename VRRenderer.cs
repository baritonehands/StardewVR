using System;
using System.Runtime.InteropServices;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using StardewModdingAPI;
using StardewValley;
using Valve.VR;

namespace StardewVR
{
    public class VRRenderer : IDisposable
    {
        private readonly IMonitor monitor;
        private readonly ModConfig config;
        
        private CVRSystem vrSystem;
        private Texture_t leftEyeTexture;
        private Texture_t rightEyeTexture;
        private RenderTarget2D leftEyeRenderTarget;
        private RenderTarget2D rightEyeRenderTarget;
        
        // For getting actual D3D11 texture pointers
        private IntPtr leftTexturePtr = IntPtr.Zero;
        private IntPtr rightTexturePtr = IntPtr.Zero;
        
        // Simple pixel texture for drawing
        private Texture2D pixelTexture;
        
        public bool IsVRActive { get; private set; }
        
        // VR pose data
        private TrackedDevicePose_t[] poses = new TrackedDevicePose_t[OpenVR.k_unMaxTrackedDeviceCount];
        
        // Recommended render target size
        private uint renderWidth;
        private uint renderHeight;
        
        private bool isInitialized = false;
        private int frameCount = 0;

        // D3D11 interop
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr LoadLibrary(string lpFileName);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr GetProcAddress(IntPtr hModule, string lpProcName);

        public VRRenderer(IMonitor monitor, ModConfig config)
        {
            this.monitor = monitor;
            this.config = config;
        }

        public bool Initialize()
        {
            this.monitor.Log("=== VR Initialization Starting ===", LogLevel.Info);
            
            try
            {
                // Initialize OpenVR
                EVRInitError error = EVRInitError.None;
                this.vrSystem = OpenVR.Init(ref error, EVRApplicationType.VRApplication_Scene);

                this.monitor.Log($"OpenVR Init Error Code: {error}", LogLevel.Info);

                if (error != EVRInitError.None)
                {
                    this.monitor.Log($"OpenVR initialization failed: {error}", LogLevel.Error);
                    this.monitor.Log("MAKE SURE STEAMVR IS RUNNING!", LogLevel.Error);
                    return false;
                }

                if (this.vrSystem == null)
                {
                    this.monitor.Log("VR System is null!", LogLevel.Error);
                    return false;
                }

                // Get recommended render target size
                this.vrSystem.GetRecommendedRenderTargetSize(ref renderWidth, ref renderHeight);
                this.monitor.Log($"VR Render Target: {renderWidth}x{renderHeight}", LogLevel.Info);

                // Initialize render targets
                InitializeRenderTargets();

                // Check compositor
                if (OpenVR.Compositor == null)
                {
                    this.monitor.Log("OpenVR Compositor not available!", LogLevel.Error);
                    return false;
                }

                this.isInitialized = true;
                this.monitor.Log("=== VR READY! Press F9 to activate ===", LogLevel.Info);
                ToggleVR();
                return true;
            }
            catch (Exception ex)
            {
                this.monitor.Log($"VR Init Exception: {ex.Message}", LogLevel.Error);
                this.monitor.Log($"Stack: {ex.StackTrace}", LogLevel.Error);
                return false;
            }
        }

        private void InitializeRenderTargets()
        {
            var graphicsDevice = Game1.graphics.GraphicsDevice;
            
            // Create render targets
            this.leftEyeRenderTarget = new RenderTarget2D(
                graphicsDevice,
                (int)renderWidth,
                (int)renderHeight,
                false,
                SurfaceFormat.Color,
                DepthFormat.None
            );

            this.rightEyeRenderTarget = new RenderTarget2D(
                graphicsDevice,
                (int)renderWidth,
                (int)renderHeight,
                false,
                SurfaceFormat.Color,
                DepthFormat.None
            );

            // Create a simple 1x1 white pixel texture for drawing
            this.pixelTexture = new Texture2D(graphicsDevice, 1, 1);
            this.pixelTexture.SetData(new[] { Color.White });

            // Try to get actual texture pointers
            leftTexturePtr = TryGetTexturePointer(this.leftEyeRenderTarget, "Left");
            rightTexturePtr = TryGetTexturePointer(this.rightEyeRenderTarget, "Right");

            // Setup textures for OpenVR
            this.leftEyeTexture = new Texture_t
            {
                handle = leftTexturePtr,
                eType = ETextureType.DirectX,
                eColorSpace = EColorSpace.Gamma
            };

            this.rightEyeTexture = new Texture_t
            {
                handle = rightTexturePtr,
                eType = ETextureType.DirectX,
                eColorSpace = EColorSpace.Gamma
            };
            
            this.monitor.Log($"Texture pointers - Left: {leftTexturePtr}, Right: {rightTexturePtr}", LogLevel.Info);
            this.monitor.Log("Render targets created successfully", LogLevel.Info);
        }

        private IntPtr TryGetTexturePointer(RenderTarget2D renderTarget, string eyeName)
        {
            try
            {
                // Try reflection to get internal texture handle
                var textureField = typeof(Texture2D).GetField("texture", 
                    System.Reflection.BindingFlags.NonPublic | 
                    System.Reflection.BindingFlags.Instance);
                
                if (textureField != null)
                {
                    var textureObj = textureField.GetValue(renderTarget);
                    this.monitor.Log($"{eyeName} eye texture object: {textureObj?.GetType().Name}", LogLevel.Debug);
                    
                    if (textureObj != null)
                    {
                        // Try to find a pointer property
                        var ptrProp = textureObj.GetType().GetProperty("NativePointer");
                        if (ptrProp != null)
                        {
                            IntPtr ptr = (IntPtr)ptrProp.GetValue(textureObj);
                            this.monitor.Log($"{eyeName} eye NativePointer: {ptr}", LogLevel.Debug);
                            return ptr;
                        }
                        
                        // Try alternative property names
                        ptrProp = textureObj.GetType().GetProperty("Handle");
                        if (ptrProp != null)
                        {
                            IntPtr ptr = (IntPtr)ptrProp.GetValue(textureObj);
                            this.monitor.Log($"{eyeName} eye Handle: {ptr}", LogLevel.Debug);
                            return ptr;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                this.monitor.Log($"Failed to get {eyeName} texture pointer via reflection: {ex.Message}", LogLevel.Warn);
            }

            // Fallback: return zero and let OpenVR give us a specific error
            this.monitor.Log($"{eyeName} eye using fallback IntPtr.Zero", LogLevel.Warn);
            return IntPtr.Zero;
        }

        public void UpdateTracking()
        {
            if (!IsVRActive || !isInitialized)
                return;

            try
            {
                OpenVR.Compositor?.WaitGetPoses(poses, new TrackedDevicePose_t[0]);
            }
            catch (Exception ex)
            {
                if (frameCount % 300 == 0) // Log every 5 seconds
                    this.monitor.Log($"Tracking error: {ex.Message}", LogLevel.Warn);
            }
        }

        public void RenderWorldVR(SpriteBatch spriteBatch)
        {
            // Don't render here - will render in ComposeVRFrame
        }

        public void ComposeVRFrame(SpriteBatch spriteBatch)
        {
            if (!IsVRActive || !isInitialized)
                return;

            frameCount++;

            var graphicsDevice = Game1.graphics.GraphicsDevice;

            try
            {
                // Save current render target
                var previousTargets = graphicsDevice.GetRenderTargets();

                // Create our own SpriteBatch to avoid conflicts
                using (SpriteBatch vrBatch = new SpriteBatch(graphicsDevice))
                {
                    // === RENDER LEFT EYE ===
                    graphicsDevice.SetRenderTarget(this.leftEyeRenderTarget);
                    graphicsDevice.Clear(Color.Blue);
                    
                    vrBatch.Begin(SpriteSortMode.Immediate, BlendState.AlphaBlend);
                    DrawTestPattern(vrBatch, "LEFT", Color.Red);
                    vrBatch.End();

                    // === RENDER RIGHT EYE ===
                    graphicsDevice.SetRenderTarget(this.rightEyeRenderTarget);
                    graphicsDevice.Clear(Color.Green);
                    
                    vrBatch.Begin(SpriteSortMode.Immediate, BlendState.AlphaBlend);
                    DrawTestPattern(vrBatch, "RIGHT", Color.Yellow);
                    vrBatch.End();

                    // Restore original render target
                    if (previousTargets.Length > 0)
                    {
                        graphicsDevice.SetRenderTargets(previousTargets);
                    }
                    else
                    {
                        graphicsDevice.SetRenderTarget(null);
                    }
                }

                // Submit to VR
                SubmitToVR();

                // Show on desktop
                if (this.config.ShowCompanionWindow)
                {
                    RenderCompanionWindow(graphicsDevice);
                }

                // Log occasionally
                if (frameCount % 120 == 0)
                {
                    this.monitor.Log($"VR Active - Frame {frameCount}", LogLevel.Debug);
                }
            }
            catch (Exception ex)
            {
                if (frameCount % 60 == 0)
                {
                    this.monitor.Log($"Render error: {ex.Message}", LogLevel.Error);
                }
            }
        }

        private void DrawTestPattern(SpriteBatch spriteBatch, string eyeName, Color squareColor)
        {
            int width = (int)renderWidth;
            int height = (int)renderHeight;

            // Draw a big colored square in the center
            int squareSize = 400;
            int centerX = width / 2 - squareSize / 2;
            int centerY = height / 2 - squareSize / 2;
            
            spriteBatch.Draw(
                this.pixelTexture,
                new Rectangle(centerX, centerY, squareSize, squareSize),
                squareColor
            );

            // Draw 4 corner markers
            int cornerSize = 150;
            
            // Top-left (white)
            spriteBatch.Draw(this.pixelTexture, new Rectangle(50, 50, cornerSize, cornerSize), Color.White);
            
            // Top-right (cyan)
            spriteBatch.Draw(this.pixelTexture, new Rectangle(width - 200, 50, cornerSize, cornerSize), Color.Cyan);
            
            // Bottom-left (magenta)
            spriteBatch.Draw(this.pixelTexture, new Rectangle(50, height - 200, cornerSize, cornerSize), Color.Magenta);
            
            // Bottom-right (white)
            spriteBatch.Draw(this.pixelTexture, new Rectangle(width - 200, height - 200, cornerSize, cornerSize), Color.White);

            // Draw an animated moving circle
            int circleX = centerX + (int)(Math.Sin(frameCount * 0.05) * 300);
            int circleY = centerY;
            int circleSize = 80;
            
            spriteBatch.Draw(
                this.pixelTexture,
                new Rectangle(circleX, circleY, circleSize, circleSize),
                Color.Orange
            );
        }

        private void SubmitToVR()
        {
            var bounds = new VRTextureBounds_t
            {
                uMin = 0.0f,
                uMax = 1.0f,
                vMin = 0.0f,
                vMax = 1.0f
            };

            EVRCompositorError leftError = OpenVR.Compositor.Submit(
                EVREye.Eye_Left,
                ref this.leftEyeTexture,
                ref bounds,
                EVRSubmitFlags.Submit_Default
            );

            EVRCompositorError rightError = OpenVR.Compositor.Submit(
                EVREye.Eye_Right,
                ref this.rightEyeTexture,
                ref bounds,
                EVRSubmitFlags.Submit_Default
            );

            // Log errors occasionally
            if ((leftError != EVRCompositorError.None || rightError != EVRCompositorError.None) && frameCount % 120 == 0)
            {
                this.monitor.Log($"Submit error - L:{leftError} R:{rightError}", LogLevel.Warn);
                
                if (leftTexturePtr == IntPtr.Zero || rightTexturePtr == IntPtr.Zero)
                {
                    this.monitor.Log("Texture pointers are null - this is why Submit is failing!", LogLevel.Error);
                    this.monitor.Log("MonoGame/FNA doesn't expose DirectX texture pointers easily.", LogLevel.Error);
                }
            }
        }

        private void RenderCompanionWindow(GraphicsDevice graphicsDevice)
        {
            try
            {
                using (SpriteBatch companionBatch = new SpriteBatch(graphicsDevice))
                {
                    var screenBounds = new Rectangle(0, 0, graphicsDevice.Viewport.Width, graphicsDevice.Viewport.Height);
                    
                    companionBatch.Begin(SpriteSortMode.Immediate, BlendState.Opaque);
                    companionBatch.Draw(this.leftEyeRenderTarget, screenBounds, Color.White);
                    companionBatch.End();
                }
            }
            catch (Exception ex)
            {
                if (frameCount % 300 == 0)
                    this.monitor.Log($"Companion window error: {ex.Message}", LogLevel.Warn);
            }
        }

        public void ToggleVR()
        {
            this.IsVRActive = !this.IsVRActive;
            
            this.monitor.Log($"===== VR MODE: {(this.IsVRActive ? "ON" : "OFF")} =====", LogLevel.Info);
            
            if (this.IsVRActive && !this.isInitialized)
            {
                this.monitor.Log("Initializing VR now...", LogLevel.Info);
                Initialize();
            }

            if (this.IsVRActive)
            {
                this.monitor.Log("Looking for VR display...", LogLevel.Info);
                this.monitor.Log("Companion window should show: BLUE with RED square", LogLevel.Info);
                this.monitor.Log("Check SMAPI console for texture pointer status", LogLevel.Info);
            }
        }

        public void Dispose()
        {
            this.monitor.Log("Shutting down VR...", LogLevel.Info);
            
            this.pixelTexture?.Dispose();
            this.leftEyeRenderTarget?.Dispose();
            this.rightEyeRenderTarget?.Dispose();

            if (this.vrSystem != null)
            {
                OpenVR.Shutdown();
                this.vrSystem = null;
            }
        }
    }
}
