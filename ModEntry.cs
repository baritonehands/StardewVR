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

            // Initialize VR IMMEDIATELY, before game starts
            this.Monitor.Log("Initializing VR before game starts...", LogLevel.Info);

            try
            {
                this.vrRenderer = new VRRenderer(this.Monitor, this.config, helper);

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
            }

            // Render VR each frame
            helper.Events.Display.RenderedWorld += OnRenderedWorld;
            helper.Events.Display.Rendered += OnRendered;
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