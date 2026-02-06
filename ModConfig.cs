namespace StardewVR
{
    public class ModConfig
    {
        /// <summary>
        /// Scale factor for VR movement to game units
        /// </summary>
        public float VRScale { get; set; } = 100.0f;

        /// <summary>
        /// Whether to show the companion window on desktop
        /// </summary>
        public bool ShowCompanionWindow { get; set; } = true;

        /// <summary>
        /// Enable smooth locomotion (vs teleport)
        /// </summary>
        public bool SmoothLocomotion { get; set; } = true;

        /// <summary>
        /// Movement speed multiplier
        /// </summary>
        public float MovementSpeed { get; set; } = 1.0f;

        /// <summary>
        /// Enable snap turning (45 degree increments)
        /// </summary>
        public bool SnapTurning { get; set; } = false;

        /// <summary>
        /// Snap turn angle in degrees
        /// </summary>
        public float SnapTurnAngle { get; set; } = 45.0f;

        /// <summary>
        /// UI distance from player in meters
        /// </summary>
        public float UIDistance { get; set; } = 1.5f;

        /// <summary>
        /// UI scale factor
        /// </summary>
        public float UIScale { get; set; } = 1.0f;

        /// <summary>
        /// Enable hand-based interaction
        /// </summary>
        public bool HandInteraction { get; set; } = true;

        /// <summary>
        /// Dominant hand (Left or Right)
        /// </summary>
        public string DominantHand { get; set; } = "Right";

        /// <summary>
        /// Enable comfort vignette during movement
        /// </summary>
        public bool ComfortVignette { get; set; } = true;

        /// <summary>
        /// Camera height offset in meters
        /// </summary>
        public float CameraHeightOffset { get; set; } = 0.0f;
    }
}
