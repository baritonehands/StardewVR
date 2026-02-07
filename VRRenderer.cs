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

        // SharpDX textures
        private SharpDX.Direct3D11.Texture2D leftDXTexture;
        private SharpDX.Direct3D11.Texture2D rightDXTexture;
        private SharpDX.Direct3D11.Device dxDevice;

        private Texture2D pixelTexture;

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
            this.monitor.Log("=== VR Initialization ===", LogLevel.Info);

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
                this.monitor.Log($"Render size: {renderWidth}x{renderHeight}", LogLevel.Info);

                InitializeDirectX();
                InitializeRenderTargets();

                if (OpenVR.Compositor == null)
                {
                    this.monitor.Log("No compositor!", LogLevel.Error);
                    return false;
                }

                this.isInitialized = true;
                this.monitor.Log("=== VR READY! Press F9 to activate ===", LogLevel.Info);
                ToggleVR();
                return true;
            }
            catch (Exception ex)
            {
                this.monitor.Log($"Init error: {ex.Message}", LogLevel.Error);
                return false;
            }
        }

        private void InitializeDirectX()
        {
            this.dxDevice = new SharpDX.Direct3D11.Device(
                SharpDX.Direct3D.DriverType.Hardware,
                SharpDX.Direct3D11.DeviceCreationFlags.BgraSupport
            );

            this.monitor.Log($"D3D11 device: {this.dxDevice.NativePointer}", LogLevel.Info);
        }

        private void InitializeRenderTargets()
        {
            var gd = Game1.graphics.GraphicsDevice;

            this.leftEyeRenderTarget = new RenderTarget2D(gd, (int)renderWidth, (int)renderHeight, false, SurfaceFormat.Color, DepthFormat.None);
            this.rightEyeRenderTarget = new RenderTarget2D(gd, (int)renderWidth, (int)renderHeight, false, SurfaceFormat.Color, DepthFormat.None);
            this.pixelTexture = new Texture2D(gd, 1, 1);
            this.pixelTexture.SetData(new[] { Color.White });

            var desc = new SharpDX.Direct3D11.Texture2DDescription
            {
                Width = (int)renderWidth,
                Height = (int)renderHeight,
                MipLevels = 1,
                ArraySize = 1,
                Format = SharpDX.DXGI.Format.R8G8B8A8_UNorm,
                SampleDescription = new SharpDX.DXGI.SampleDescription(1, 0),
                Usage = SharpDX.Direct3D11.ResourceUsage.Default,
                BindFlags = SharpDX.Direct3D11.BindFlags.ShaderResource | SharpDX.Direct3D11.BindFlags.RenderTarget,
                CpuAccessFlags = SharpDX.Direct3D11.CpuAccessFlags.None,
                OptionFlags = SharpDX.Direct3D11.ResourceOptionFlags.Shared
            };

            this.leftDXTexture = new SharpDX.Direct3D11.Texture2D(dxDevice, desc);
            this.rightDXTexture = new SharpDX.Direct3D11.Texture2D(dxDevice, desc);

            this.leftEyeTexture = new Texture_t { handle = leftDXTexture.NativePointer, eType = ETextureType.DirectX, eColorSpace = EColorSpace.Gamma };
            this.rightEyeTexture = new Texture_t { handle = rightDXTexture.NativePointer, eType = ETextureType.DirectX, eColorSpace = EColorSpace.Gamma };

            this.monitor.Log($"Textures: L={leftDXTexture.NativePointer} R={rightDXTexture.NativePointer}", LogLevel.Info);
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
            var gd = Game1.graphics.GraphicsDevice;

            try
            {
                var prev = gd.GetRenderTargets();

                using (var vr = new SpriteBatch(gd))
                {
                    gd.SetRenderTarget(leftEyeRenderTarget);
                    gd.Clear(Color.Blue);
                    vr.Begin();
                    DrawTest(vr, Color.Red);
                    vr.End();

                    gd.SetRenderTarget(rightEyeRenderTarget);
                    gd.Clear(Color.Green);
                    vr.Begin();
                    DrawTest(vr, Color.Yellow);
                    vr.End();

                    if (prev.Length > 0) gd.SetRenderTargets(prev);
                    else gd.SetRenderTarget(null);
                }

                CopyTextures();
                Submit();

                if (config.ShowCompanionWindow)
                {
                    using (var c = new SpriteBatch(gd))
                    {
                        c.Begin();
                        c.Draw(leftEyeRenderTarget, gd.Viewport.Bounds, Color.White);
                        c.End();
                    }
                }
            }
            catch (Exception ex)
            {
                if (frameCount % 60 == 0) this.monitor.Log($"Render: {ex.Message}", LogLevel.Error);
            }
        }

        private void CopyTextures()
        {
            var ctx = dxDevice.ImmediateContext;

            var lp = new Color[renderWidth * renderHeight];
            var rp = new Color[renderWidth * renderHeight];
            leftEyeRenderTarget.GetData(lp);
            rightEyeRenderTarget.GetData(rp);

            var lb = new byte[lp.Length * 4];
            var rb = new byte[rp.Length * 4];

            for (int i = 0; i < lp.Length; i++)
            {
                lb[i * 4] = lp[i].R; lb[i * 4 + 1] = lp[i].G; lb[i * 4 + 2] = lp[i].B; lb[i * 4 + 3] = lp[i].A;
                rb[i * 4] = rp[i].R; rb[i * 4 + 1] = rp[i].G; rb[i * 4 + 2] = rp[i].B; rb[i * 4 + 3] = rp[i].A;
            }

            var lh = GCHandle.Alloc(lb, GCHandleType.Pinned);
            var rh = GCHandle.Alloc(rb, GCHandleType.Pinned);

            try
            {
                ctx.UpdateSubresource(new SharpDX.DataBox(lh.AddrOfPinnedObject(), (int)renderWidth * 4, 0), leftDXTexture, 0);
                ctx.UpdateSubresource(new SharpDX.DataBox(rh.AddrOfPinnedObject(), (int)renderWidth * 4, 0), rightDXTexture, 0);
            }
            finally
            {
                lh.Free();
                rh.Free();
            }
        }

        private void DrawTest(SpriteBatch sb, Color col)
        {
            int w = (int)renderWidth, h = (int)renderHeight;
            sb.Draw(pixelTexture, new Rectangle(w / 2 - 200, h / 2 - 200, 400, 400), col);
            sb.Draw(pixelTexture, new Rectangle(50, 50, 150, 150), Color.White);
            sb.Draw(pixelTexture, new Rectangle(w - 200, 50, 150, 150), Color.Cyan);
            int x = w / 2 - 200 + (int)(Math.Sin(frameCount * 0.05) * 300);
            sb.Draw(pixelTexture, new Rectangle(x, h / 2 - 40, 80, 80), Color.Orange);
        }

        private void Submit()
        {
            var b = new VRTextureBounds_t { uMin = 0, uMax = 1, vMin = 0, vMax = 1 };
            var le = OpenVR.Compositor.Submit(EVREye.Eye_Left, ref leftEyeTexture, ref b, EVRSubmitFlags.Submit_Default);
            var re = OpenVR.Compositor.Submit(EVREye.Eye_Right, ref rightEyeTexture, ref b, EVRSubmitFlags.Submit_Default);

            if (frameCount % 120 == 0)
            {
                this.monitor.Log($"Submit: L={le} R={re}", LogLevel.Info);
                if (le == EVRCompositorError.None) this.monitor.Log("✓ CHECK VR HEADSET!", LogLevel.Info);
            }
        }

        public void ToggleVR()
        {
            IsVRActive = !IsVRActive;
            this.monitor.Log($"VR: {(IsVRActive ? "ON" : "OFF")}", LogLevel.Info);
            if (IsVRActive && !isInitialized) Initialize();
        }

        public void Dispose()
        {
            pixelTexture?.Dispose();
            leftEyeRenderTarget?.Dispose();
            rightEyeRenderTarget?.Dispose();
            leftDXTexture?.Dispose();
            rightDXTexture?.Dispose();
            dxDevice?.Dispose();
            if (vrSystem != null) OpenVR.Shutdown();
        }
    }
}