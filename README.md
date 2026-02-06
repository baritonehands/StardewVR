# Stardew Valley VR Mod

This SMAPI mod adds virtual reality support to Stardew Valley using OpenVR.

## ⚠️ Important Notes

This is a **foundational implementation** that demonstrates the core concepts of VR rendering in Stardew Valley. Due to the game's 2D nature, implementing full VR requires significant additional work:

### Current Limitations
- Stardew Valley is fundamentally a 2D sprite-based game
- The game doesn't have a 3D camera system
- Most assets are 2D sprites, not 3D models
- UI would need complete redesign for VR interaction

### What This Mod Provides
- VR headset tracking integration via OpenVR
- Stereoscopic rendering framework
- Controller input handling
- Basic head tracking for camera movement
- Configurable VR settings

## Requirements

1. **Stardew Valley** (PC version)
2. **SMAPI** 3.0 or later ([Download here](https://smapi.io/))
3. **OpenVR Runtime** (SteamVR or other OpenVR-compatible runtime)
4. **VR Headset** (HTC Vive, Valve Index, Oculus Rift, etc.)
5. **.NET 6.0 SDK** (for building)

## Installation

### Option 1: Build from Source

1. Install the .NET 6.0 SDK
2. Download/clone this repository
3. Download the OpenVR SDK:
   - Get `openvr_api.dll` from [OpenVR on GitHub](https://github.com/ValveSoftware/openvr)
   - Place it in `StardewVR/lib/openvr_api.dll`
4. Build the project:
   ```bash
   dotnet build
   ```
5. Copy the output from `bin/Debug/net6.0/` to your Stardew Valley `Mods` folder

### Option 2: Manual Installation

1. Download the compiled mod files
2. Extract to `Stardew Valley/Mods/StardewVR/`
3. Ensure `openvr_api.dll` is in the mod folder

## Usage

1. Start SteamVR (or your OpenVR runtime)
2. Launch Stardew Valley through SMAPI
3. Press **F9** to toggle VR mode on/off
4. The mod will initialize VR tracking and rendering

## Configuration

Edit `config.json` in the mod folder to customize settings:

```json
{
  "VRScale": 100.0,              // Scale factor for VR to game units
  "ShowCompanionWindow": true,   // Show game on desktop monitor
  "SmoothLocomotion": true,      // Enable smooth movement
  "MovementSpeed": 1.0,          // Movement speed multiplier
  "SnapTurning": false,          // Enable snap turning
  "SnapTurnAngle": 45.0,         // Degrees per snap turn
  "UIDistance": 1.5,             // UI distance in meters
  "UIScale": 1.0,                // UI scale factor
  "HandInteraction": true,       // Enable hand-based interaction
  "DominantHand": "Right",       // Left or Right
  "ComfortVignette": true,       // Vignette during movement
  "CameraHeightOffset": 0.0      // Height adjustment in meters
}
```

## Controls

- **F9**: Toggle VR mode
- **VR Controllers**: (Implementation depends on game interaction design)
  - Trigger: Interact/Use tool
  - Touchpad: Movement (if smooth locomotion enabled)
  - Grip: Pick up items
  - Menu button: Open game menu

## Technical Implementation

### Architecture

The mod consists of several key components:

1. **ModEntry.cs**: SMAPI entry point, event handling
2. **VRRenderer.cs**: Handles VR display and stereoscopic rendering
3. **VRInputHandler.cs**: Manages VR controller input
4. **ModConfig.cs**: Configuration options

### How It Works

1. **Initialization**: When the game launches, the mod initializes OpenVR
2. **Tracking Update**: Each frame, HMD and controller positions are tracked
3. **Dual Rendering**: The game scene is rendered twice (once per eye):
   - Left eye render target
   - Right eye render target
   - With appropriate stereo separation
4. **Composition**: Frames are submitted to the VR compositor
5. **Input Processing**: Controller inputs are translated to game actions

### Key Challenges

**2D to 3D Translation**:
- The game renders 2D sprites in layers
- VR requires proper depth perception
- Solution: Render sprites at different Z-depths based on layer

**Camera System**:
- Stardew uses a simple 2D viewport
- VR needs 6DOF (six degrees of freedom) camera
- Solution: Apply head tracking offsets to viewport position

**UI Rendering**:
- Game UI is screen-space 2D
- VR needs world-space or head-locked UI
- Solution: Render UI to texture and place in 3D space

**Performance**:
- VR requires 90+ FPS for comfort
- Rendering twice per frame is demanding
- Solution: Optimize render targets, use appropriate resolution

## Extending This Mod

### Adding 3D Elements

To make the VR experience more immersive:

```csharp
// Example: Render tools as 3D models
public void RenderToolModel(SpriteBatch spriteBatch, Vector3 position)
{
    // Load 3D model for current tool
    Model toolModel = LoadToolModel(Game1.player.CurrentTool);
    
    // Position at controller location
    Matrix world = Matrix.CreateTranslation(position);
    
    // Render the model
    DrawModel(toolModel, world);
}
```

### Implementing Teleport Movement

```csharp
public void UpdateTeleportMovement()
{
    if (vrInput.IsButtonPressed(VRController.Right, EVRButtonId.k_EButton_SteamVR_Touchpad))
    {
        Vector2 touchpad = vrInput.GetTouchpadAxis(VRController.Right);
        Vector3 direction = CalculateDirectionFromTouchpad(touchpad);
        
        // Show teleport arc
        ShowTeleportArc(direction);
        
        // On button release, teleport
        if (vrInput.IsButtonReleased(VRController.Right, EVRButtonId.k_EButton_SteamVR_Touchpad))
        {
            TeleportPlayer(direction);
        }
    }
}
```

### Adding Hand Presence

```csharp
public void RenderHands()
{
    // Render hand models at controller positions
    RenderHandModel(vrInput.LeftControllerPosition, vrInput.LeftControllerRotation);
    RenderHandModel(vrInput.RightControllerPosition, vrInput.RightControllerRotation);
}
```

## Troubleshooting

**VR not initializing:**
- Ensure SteamVR is running
- Check SMAPI console for error messages
- Verify `openvr_api.dll` is present

**Poor performance:**
- Lower render target resolution in code
- Disable companion window
- Close other applications

**Controllers not working:**
- Check SteamVR controller bindings
- Verify controllers are tracked
- Review SMAPI console for controller detection messages

**Display issues:**
- Ensure graphics drivers are updated
- Try different texture formats in code
- Check VR compositor settings

## Contributing

This is a foundational implementation. Contributions welcome for:
- 3D asset integration
- Improved locomotion systems
- VR-optimized UI
- Performance optimizations
- Additional controller interactions

## Credits

- **SMAPI**: Pathoschild and contributors
- **OpenVR**: Valve Corporation
- **Stardew Valley**: ConcernedApe

## License

This mod is provided as-is for educational purposes. Stardew Valley is © ConcernedApe.

## Disclaimer

This is an experimental mod. VR functionality in a 2D game has inherent limitations. Motion sickness and discomfort may occur. Use at your own risk.
