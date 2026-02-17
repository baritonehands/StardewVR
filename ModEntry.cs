using System;
using StardewModdingAPI;
using StardewModdingAPI.Events;
using StardewValley;

namespace StardewVR
{
    public class ModEntry : Mod
    {
        private ModConfig config;
        private VRRenderer vrRenderer;

        public override void Entry(IModHelper helper)
        {
            this.config = this.Helper.ReadConfig<ModConfig>();

            this.Monitor.Log("Stardew Valley VR mod loaded!", LogLevel.Info);

            // Initialize VR AFTER game launches, not during mod load
            helper.Events.GameLoop.GameLaunched += OnGameLaunched;
            
            // Update and render VR each frame
            helper.Events.GameLoop.UpdateTicked += OnUpdateTicked;
            helper.Events.Display.RenderedWorld += OnRenderedWorld;
            helper.Events.Display.Rendered += OnRendered;
        }

        private void OnGameLaunched(object sender, GameLaunchedEventArgs e)
        {
            this.Monitor.Log("Game launched, initializing VR...", LogLevel.Info);

            try
            {
                this.vrRenderer = new VRRenderer(this.Monitor, this.config, this.Helper);

                if (this.vrRenderer.Initialize())
                {
                    this.Monitor.Log("✓ VR initialized successfully!", LogLevel.Info);
                }
                else
                {
                    this.Monitor.Log("Failed to initialize VR", LogLevel.Warn);
                }
            }
            catch (Exception ex)
            {
                this.Monitor.Log($"VR init error: {ex.Message}", LogLevel.Error);
                this.Monitor.Log($"Stack: {ex.StackTrace}", LogLevel.Error);
            }
        }

        private void OnUpdateTicked(object sender, UpdateTickedEventArgs e)
        {
            try
            {
                this.vrRenderer?.UpdateTracking();
            }
            catch (Exception ex)
            {
                this.Monitor.Log($"VR tracking update error: {ex.Message}", LogLevel.Error);
            }
        }

        private void OnRenderedWorld(object sender, RenderedWorldEventArgs e)
        {
            try
            {
                this.vrRenderer?.RenderWorldVR(e.SpriteBatch);
            }
            catch (Exception ex)
            {
                this.Monitor.Log($"VR world render error: {ex.Message}", LogLevel.Error);
            }
        }

        private void OnRendered(object sender, RenderedEventArgs e)
        {
            try
            {
                this.vrRenderer?.ComposeVRFrame(e.SpriteBatch);
            }
            catch (Exception ex)
            {
                this.Monitor.Log($"VR frame compose error: {ex.Message}", LogLevel.Error);
            }
        }
    }
}