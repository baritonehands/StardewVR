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

            // Initialize VR on game launch
            helper.Events.GameLoop.GameLaunched += OnGameLaunched;

            // Render VR each frame
            helper.Events.Display.RenderedWorld += OnRenderedWorld;
            helper.Events.Display.Rendered += OnRendered;
        }

        private void OnGameLaunched(object sender, GameLaunchedEventArgs e)
        {
            try
            {
                this.vrRenderer = new VRRenderer(this.Monitor, this.config);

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
                this.Monitor.Log($"VR initialization error: {ex.Message}", LogLevel.Error);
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