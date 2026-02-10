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
        private CVROverlay vrOverlay;
        private ulong overlayHandle = 0;

        private SharpDX.Direct3D11.Device d3dDevice;
        private SharpDX.Direct3D11.Texture2D overlayTexture;

        private uint renderWidth = 1920;
        private uint renderHeight = 1080;

        public bool IsVRActive { get; private set; }
        private bool isInitialized = false;
        private int frameCount = 0;

        public VRRenderer(IMonitor monitor, ModConfig config)
        {
            this.monitor = monitor;
            this.config = config;
        }

        public bool Initialize()
        {
            this.monitor.Log("=== OPENVR.NET 0.8.5 OVERLAY TEST ===", LogLevel.Info);

            try
            {
                // Initialize OpenVR
                var error = EVRInitError.None;
                vrSystem = Valve.VR.OpenVR.System;

                if (vrSystem == null)
                {
                    // Need to initialize first
                    Valve.VR.OpenVR.InitInternal(ref error, EVRApplicationType.VRApplication_Overlay);
                    vrSystem = Valve.VR.OpenVR.System;
                }

                if (vrSystem == null)
                {
                    this.monitor.Log($"OpenVR Init failed: {error}", LogLevel.Error);
                    return false;
                }

                this.monitor.Log("✓ OpenVR initialized!", LogLevel.Info);

                // Get overlay interface
                vrOverlay = Valve.VR.OpenVR.Overlay;

                if (vrOverlay == null)
                {
                    this.monitor.Log("Overlay interface not available", LogLevel.Error);
                    return false;
                }

                this.monitor.Log("✓ Overlay interface available", LogLevel.Info);

                // Create overlay
                var overlayError = vrOverlay.CreateOverlay("stardewvr.test", "Stardew VR", ref overlayHandle);

                if (overlayError != EVROverlayError.None)
                {
                    this.monitor.Log($"CreateOverlay failed: {overlayError}", LogLevel.Error);
                    return false;
                }

                this.monitor.Log($"✓ Overlay created! Handle: {overlayHandle}", LogLevel.Info);

                // Configure overlay
                vrOverlay.SetOverlayWidthInMeters(overlayHandle, 2.5f);

                // Position it in front of user
                var transform = new HmdMatrix34_t();
                transform.m0 = 1; transform.m1 = 0; transform.m2 = 0; transform.m3 = 0;
                transform.m4 = 0; transform.m5 = 1; transform.m6 = 0; transform.m7 = 1.5f;
                transform.m8 = 0; transform.m9 = 0; transform.m10 = 1; transform.m11 = -3.0f;

                vrOverlay.SetOverlayTransformAbsolute(overlayHandle, ETrackingUniverseOrigin.TrackingUniverseStanding, ref transform);

                this.monitor.Log("✓ Overlay positioned", LogLevel.Info);

                // Create DirectX texture
                CreateTexture();

                // Show overlay
                vrOverlay.ShowOverlay(overlayHandle);

                this.monitor.Log("✓✓✓ OVERLAY SHOULD BE VISIBLE! ✓✓✓", LogLevel.Info);
                this.monitor.Log("Check your VR headset for a floating rainbow screen!", LogLevel.Info);

                this.isInitialized = true;
                this.IsVRActive = true;
                return true;
            }
            catch (Exception ex)
            {
                this.monitor.Log($"Init error: {ex.Message}", LogLevel.Error);
                this.monitor.Log($"Stack: {ex.StackTrace}", LogLevel.Error);
                return false;
            }
        }

        private void CreateTexture()
        {
            // Create D3D device
            d3dDevice = new SharpDX.Direct3D11.Device(
                SharpDX.Direct3D.DriverType.Hardware,
                SharpDX.Direct3D11.DeviceCreationFlags.BgraSupport
            );

            this.monitor.Log($"✓ D3D11 device created", LogLevel.Info);

            // Create texture
            var desc = new SharpDX.Direct3D11.Texture2DDescription
            {
                Width = (int)renderWidth,
                Height = (int)renderHeight,
                MipLevels = 1,
                ArraySize = 1,
                Format = SharpDX.DXGI.Format.B8G8R8A8_UNorm,
                SampleDescription = new SharpDX.DXGI.SampleDescription(1, 0),
                Usage = SharpDX.Direct3D11.ResourceUsage.Default,
                BindFlags = SharpDX.Direct3D11.BindFlags.RenderTarget | SharpDX.Direct3D11.BindFlags.ShaderResource,
                CpuAccessFlags = SharpDX.Direct3D11.CpuAccessFlags.None,
                OptionFlags = SharpDX.Direct3D11.ResourceOptionFlags.Shared
            };

            overlayTexture = new SharpDX.Direct3D11.Texture2D(d3dDevice, desc);

            this.monitor.Log($"✓ Texture created: {overlayTexture.NativePointer}", LogLevel.Info);
        }

        public void UpdateTracking() { }
        public void RenderWorldVR(SpriteBatch spriteBatch) { }

        public void ComposeVRFrame(SpriteBatch spriteBatch)
        {
            if (!IsVRActive || !isInitialized) return;

            frameCount++;

            try
            {
                // Render animated colors to texture
                RenderToTexture();

                // Create OpenVR texture struct
                var vrTexture = new Texture_t();
                vrTexture.handle = overlayTexture.NativePointer;
                vrTexture.eType = ETextureType.DirectX;
                vrTexture.eColorSpace = EColorSpace.Auto;

                // Submit to overlay
                var error = vrOverlay.SetOverlayTexture(overlayHandle, ref vrTexture);

                if (frameCount % 120 == 0)
                {
                    this.monitor.Log($"Frame {frameCount}", LogLevel.Info);
                    this.monitor.Log($"SetOverlayTexture: {error}", LogLevel.Info);

                    if (error == EVROverlayError.None)
                    {
                        this.monitor.Log("✓ Texture submitted successfully!", LogLevel.Info);
                    }
                    else
                    {
                        this.monitor.Log($"Texture submit error: {error}", LogLevel.Warn);
                    }
                }
            }
            catch (Exception ex)
            {
                if (frameCount % 60 == 0)
                    this.monitor.Log($"Frame error: {ex.Message}", LogLevel.Error);
            }
        }

        private void RenderToTexture()
        {
            var ctx = d3dDevice.ImmediateContext;

            using (var rtv = new SharpDX.Direct3D11.RenderTargetView(d3dDevice, overlayTexture))
            {
                // Animated rainbow
                float t = frameCount / 60.0f;
                float r = (float)(Math.Sin(t) * 0.5 + 0.5);
                float g = (float)(Math.Sin(t + 2.0) * 0.5 + 0.5);
                float b = (float)(Math.Sin(t + 4.0) * 0.5 + 0.5);

                ctx.ClearRenderTargetView(rtv, new SharpDX.Mathematics.Interop.RawColor4(r, g, b, 1.0f));
            }
        }

        public void ToggleVR()
        {
            IsVRActive = !IsVRActive;
            if (IsVRActive && !isInitialized) Initialize();
        }

        public void Dispose()
        {
            this.monitor.Log("Cleaning up VR...", LogLevel.Info);

            if (vrOverlay != null && overlayHandle != 0)
            {
                try
                {
                    vrOverlay.DestroyOverlay(overlayHandle);
                }
                catch { }
            }

            overlayTexture?.Dispose();
            d3dDevice?.Dispose();

            try
            {
                Valve.VR.OpenVR.ShutdownInternal();
            }
            catch { }
        }
    }
}