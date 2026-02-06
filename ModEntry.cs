using System;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using StardewModdingAPI;
using StardewModdingAPI.Events;
using StardewValley;

namespace StardewVR
{
    public class ModEntry : Mod
    {
        private VRRenderer vrRenderer;
        private VRInputHandler vrInput;
        private ModConfig config;

        public override void Entry(IModHelper helper)
        {
            this.config = helper.ReadConfig<ModConfig>();

            // Subscribe to events
            helper.Events.GameLoop.GameLaunched += OnGameLaunched;
            helper.Events.GameLoop.UpdateTicking += OnUpdateTicking;
            helper.Events.Display.RenderedWorld += OnRenderedWorld;
            helper.Events.Display.Rendered += OnRendered;
            helper.Events.Input.ButtonPressed += OnButtonPressed;

            // Subscribe to cleanup event
            helper.Events.GameLoop.ReturnedToTitle += OnReturnedToTitle;

            this.Monitor.Log("Stardew Valley VR mod loaded!", LogLevel.Info);
        }

        private void OnGameLaunched(object sender, GameLaunchedEventArgs e)
        {
            try
            {
                // Initialize VR system
                this.vrRenderer = new VRRenderer(this.Monitor, this.config);
                this.vrInput = new VRInputHandler(this.Monitor);

                if (this.vrRenderer.Initialize())
                {
                    this.Monitor.Log("VR system initialized successfully!", LogLevel.Info);
                }
                else
                {
                    this.Monitor.Log("Failed to initialize VR system. Running in standard mode.", LogLevel.Warn);
                }
            }
            catch (Exception ex)
            {
                this.Monitor.Log($"Error initializing VR: {ex.Message}", LogLevel.Error);
            }
        }

        private void OnUpdateTicking(object sender, UpdateTickingEventArgs e)
        {
            if (this.vrRenderer?.IsVRActive == true)
            {
                // Update VR tracking data
                this.vrRenderer.UpdateTracking();
                this.vrInput?.Update();
            }
        }

        private void OnRenderedWorld(object sender, RenderedWorldEventArgs e)
        {
            if (this.vrRenderer?.IsVRActive == true)
            {
                // Render world for VR (left and right eye)
                this.vrRenderer.RenderWorldVR(e.SpriteBatch);
            }
        }

        private void OnRendered(object sender, RenderedEventArgs e)
        {
            if (this.vrRenderer?.IsVRActive == true)
            {
                // Final VR composition
                this.vrRenderer.ComposeVRFrame(e.SpriteBatch);
            }
        }

        private void OnButtonPressed(object sender, ButtonPressedEventArgs e)
        {
            // Toggle VR mode with a key
            if (e.Button == SButton.F9)
            {
                if (this.vrRenderer != null)
                {
                    this.vrRenderer.ToggleVR();
                    this.Monitor.Log($"VR mode {(this.vrRenderer.IsVRActive ? "enabled" : "disabled")}", LogLevel.Info);
                }
            }
        }

        private void OnReturnedToTitle(object sender, ReturnedToTitleEventArgs e)
        {
            // Clean up VR resources when returning to title
            CleanupVR();
        }

        private void CleanupVR()
        {
            try
            {
                this.vrRenderer?.Dispose();
                this.vrRenderer = null;
                this.vrInput = null;
            }
            catch (Exception ex)
            {
                this.Monitor.Log($"Error cleaning up VR: {ex.Message}", LogLevel.Error);
            }
        }
    }
}
