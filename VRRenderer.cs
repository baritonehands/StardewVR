using System;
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
        
        public bool IsVRActive { get; private set; }
        
        // VR pose data
        private TrackedDevicePose_t[] poses = new TrackedDevicePose_t[OpenVR.k_unMaxTrackedDeviceCount];
        private Matrix headMatrix;
        private Matrix leftEyeMatrix;
        private Matrix rightEyeMatrix;
        
        // Recommended render target size
        private uint renderWidth;
        private uint renderHeight;

        public VRRenderer(IMonitor monitor, ModConfig config)
        {
            this.monitor = monitor;
            this.config = config;
        }

        public bool Initialize()
        {
            try
            {
                // Initialize OpenVR
                EVRInitError error = EVRInitError.None;
                this.vrSystem = OpenVR.Init(ref error, EVRApplicationType.VRApplication_Scene);

                if (error != EVRInitError.None)
                {
                    this.monitor.Log($"OpenVR initialization failed: {OpenVR.GetStringForHmdError(error)}", LogLevel.Error);
                    return false;
                }

                // Get recommended render target size
                this.vrSystem.GetRecommendedRenderTargetSize(ref renderWidth, ref renderHeight);
                this.monitor.Log($"VR render target size: {renderWidth}x{renderHeight}", LogLevel.Info);

                // Initialize render targets
                InitializeRenderTargets();

                // Setup compositor
                if (OpenVR.Compositor == null)
                {
                    this.monitor.Log("OpenVR Compositor not available", LogLevel.Error);
                    return false;
                }

                // Get eye projection matrices
                Matrix leftProjection = GetHmdMatrixProjection(EVREye.Eye_Left);
                Matrix rightProjection = GetHmdMatrixProjection(EVREye.Eye_Right);
                
                // Get eye to head transforms
                Matrix leftEyeTransform = GetHmdMatrixPose(EVREye.Eye_Left);
                Matrix rightEyeTransform = GetHmdMatrixPose(EVREye.Eye_Right);

                this.monitor.Log("VR system initialized successfully", LogLevel.Info);
                return true;
            }
            catch (Exception ex)
            {
                this.monitor.Log($"Failed to initialize VR: {ex.Message}", LogLevel.Error);
                return false;
            }
        }

        private void InitializeRenderTargets()
        {
            var graphicsDevice = Game1.graphics.GraphicsDevice;
            
            // Create render targets for each eye
            this.leftEyeRenderTarget = new RenderTarget2D(
                graphicsDevice,
                (int)renderWidth,
                (int)renderHeight,
                false,
                SurfaceFormat.Color,
                DepthFormat.Depth24Stencil8
            );

            this.rightEyeRenderTarget = new RenderTarget2D(
                graphicsDevice,
                (int)renderWidth,
                (int)renderHeight,
                false,
                SurfaceFormat.Color,
                DepthFormat.Depth24Stencil8
            );

            // Setup textures for OpenVR submission
            this.leftEyeTexture = new Texture_t
            {
                handle = (IntPtr)this.leftEyeRenderTarget.GetHashCode(),
                eType = ETextureType.DirectX,
                eColorSpace = EColorSpace.Gamma
            };

            this.rightEyeTexture = new Texture_t
            {
                handle = (IntPtr)this.rightEyeRenderTarget.GetHashCode(),
                eType = ETextureType.DirectX,
                eColorSpace = EColorSpace.Gamma
            };
        }

        public void UpdateTracking()
        {
            if (!IsVRActive || this.vrSystem == null)
                return;

            // Wait for next frame
            OpenVR.Compositor.WaitGetPoses(poses, new TrackedDevicePose_t[0]);

            // Get HMD pose
            if (poses[OpenVR.k_unTrackedDeviceIndex_Hmd].bPoseIsValid)
            {
                this.headMatrix = ConvertSteamVRMatrix(poses[OpenVR.k_unTrackedDeviceIndex_Hmd].mDeviceToAbsoluteTracking);
            }
        }

        public void RenderWorldVR(SpriteBatch spriteBatch)
        {
            if (!IsVRActive)
                return;

            var graphicsDevice = Game1.graphics.GraphicsDevice;

            // Render left eye
            RenderEye(spriteBatch, graphicsDevice, this.leftEyeRenderTarget, EVREye.Eye_Left);

            // Render right eye
            RenderEye(spriteBatch, graphicsDevice, this.rightEyeRenderTarget, EVREye.Eye_Right);
        }

        private void RenderEye(SpriteBatch spriteBatch, GraphicsDevice graphicsDevice, RenderTarget2D target, EVREye eye)
        {
            // Set render target
            graphicsDevice.SetRenderTarget(target);
            graphicsDevice.Clear(Color.CornflowerBlue);

            // Calculate view matrix for this eye
            Matrix eyeTransform = GetHmdMatrixPose(eye);
            Matrix viewMatrix = Matrix.Invert(this.headMatrix * eyeTransform);

            // Apply VR camera transformations
            ApplyVRCamera(viewMatrix, eye);

            // The game's normal rendering will happen here
            // We're intercepting at the RenderedWorld event, so the game draws automatically

            // Reset to backbuffer
            graphicsDevice.SetRenderTarget(null);
        }

        private void ApplyVRCamera(Matrix viewMatrix, EVREye eye)
        {
            // Store original camera position
            Vector3 originalPosition = new Vector3(Game1.viewport.X, Game1.viewport.Y, 0);

            // Apply VR head tracking to camera
            // This is a simplified approach - you'd need to adjust based on game's camera system
            Vector3 headPosition = this.headMatrix.Translation;
            
            // Scale VR movement to game units
            float vrScale = this.config.VRScale;
            Game1.viewport.X += (int)(headPosition.X * vrScale);
            Game1.viewport.Y += (int)(headPosition.Z * vrScale);  // Z in VR = Y in 2D game

            // Apply stereo offset for each eye
            Matrix eyeOffset = GetHmdMatrixPose(eye);
            float stereoSeparation = eyeOffset.Translation.X * vrScale;
            Game1.viewport.X += (int)stereoSeparation;
        }

        public void ComposeVRFrame(SpriteBatch spriteBatch)
        {
            if (!IsVRActive)
                return;

            // Submit frames to OpenVR
            var leftBounds = new VRTextureBounds_t
            {
                uMin = 0.0f,
                uMax = 1.0f,
                vMin = 0.0f,
                vMax = 1.0f
            };

            var rightBounds = new VRTextureBounds_t
            {
                uMin = 0.0f,
                uMax = 1.0f,
                vMin = 0.0f,
                vMax = 1.0f
            };

            EVRCompositorError leftError = OpenVR.Compositor.Submit(
                EVREye.Eye_Left,
                ref this.leftEyeTexture,
                ref leftBounds,
                EVRSubmitFlags.Submit_Default
            );

            EVRCompositorError rightError = OpenVR.Compositor.Submit(
                EVREye.Eye_Right,
                ref this.rightEyeTexture,
                ref rightBounds,
                EVRSubmitFlags.Submit_Default
            );

            if (leftError != EVRCompositorError.None || rightError != EVRCompositorError.None)
            {
                this.monitor.Log($"VR submit error: L={leftError}, R={rightError}", LogLevel.Warn);
            }

            // Optional: render companion window (shows on desktop)
            if (this.config.ShowCompanionWindow)
            {
                RenderCompanionWindow(spriteBatch);
            }
        }

        private void RenderCompanionWindow(SpriteBatch spriteBatch)
        {
            // Draw left eye to main screen for desktop view
            var screenBounds = new Rectangle(0, 0, Game1.graphics.GraphicsDevice.Viewport.Width, Game1.graphics.GraphicsDevice.Viewport.Height);
            spriteBatch.Begin(SpriteSortMode.Immediate, BlendState.Opaque);
            spriteBatch.Draw(this.leftEyeRenderTarget, screenBounds, Color.White);
            spriteBatch.End();
        }

        public void ToggleVR()
        {
            this.IsVRActive = !this.IsVRActive;
            
            if (this.IsVRActive && this.vrSystem == null)
            {
                Initialize();
            }
        }

        private Matrix GetHmdMatrixProjection(EVREye eye)
        {
            HmdMatrix44_t projection = this.vrSystem.GetProjectionMatrix(eye, 0.1f, 1000.0f);
            return ConvertSteamVRProjection(projection);
        }

        private Matrix GetHmdMatrixPose(EVREye eye)
        {
            HmdMatrix34_t eyeToHead = this.vrSystem.GetEyeToHeadTransform(eye);
            return ConvertSteamVRMatrix(eyeToHead);
        }

        private Matrix ConvertSteamVRMatrix(HmdMatrix34_t pose)
        {
            return new Matrix(
                pose.m0, pose.m1, pose.m2, pose.m3,
                pose.m4, pose.m5, pose.m6, pose.m7,
                pose.m8, pose.m9, pose.m10, pose.m11,
                0.0f, 0.0f, 0.0f, 1.0f
            );
        }

        private Matrix ConvertSteamVRProjection(HmdMatrix44_t projection)
        {
            return new Matrix(
                projection.m0, projection.m1, projection.m2, projection.m3,
                projection.m4, projection.m5, projection.m6, projection.m7,
                projection.m8, projection.m9, projection.m10, projection.m11,
                projection.m12, projection.m13, projection.m14, projection.m15
            );
        }

        public void Dispose()
        {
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
