# Advanced VR Implementation Guide

This document provides guidance for extending the basic VR mod with more advanced features.

## 1. Implementing 3D World Layers

Stardew Valley renders in layers. To create depth in VR:

```csharp
public class VRLayerRenderer
{
    private const float LAYER_DEPTH_SPACING = 0.5f; // meters between layers
    
    public void RenderLayeredWorld(SpriteBatch spriteBatch)
    {
        // Background layer (furthest)
        RenderAtDepth(spriteBatch, GameLayers.Background, -10.0f);
        
        // Buildings layer
        RenderAtDepth(spriteBatch, GameLayers.Buildings, -5.0f);
        
        // Character layer (middle)
        RenderAtDepth(spriteBatch, GameLayers.Characters, 0.0f);
        
        // Front layer (closest)
        RenderAtDepth(spriteBatch, GameLayers.Front, 2.0f);
    }
    
    private void RenderAtDepth(SpriteBatch spriteBatch, Layer layer, float depth)
    {
        // Calculate stereo offset based on depth
        float parallax = CalculateParallax(depth);
        
        // Render with depth offset for 3D effect
        foreach (var sprite in layer.Sprites)
        {
            DrawSpriteWithDepth(spriteBatch, sprite, depth, parallax);
        }
    }
}
```

## 2. VR UI System

### World-Space Inventory

```csharp
public class VRInventoryUI
{
    private RenderTarget2D inventoryTexture;
    private Vector3 uiPosition;
    
    public void RenderInventoryInVR()
    {
        // Position UI in front of player
        Vector3 headPosition = GetHMDPosition();
        Vector3 headForward = GetHMDForward();
        
        uiPosition = headPosition + headForward * config.UIDistance;
        
        // Create floating UI panel
        RenderUIPanel(inventoryTexture, uiPosition, config.UIScale);
    }
    
    public void HandleInventoryInteraction()
    {
        // Raycast from controller
        Ray controllerRay = GetControllerRay(VRController.Right);
        
        if (RayIntersectsUI(controllerRay, out Vector2 hitPoint))
        {
            // Get UI element at hit point
            int slotIndex = GetInventorySlotAtPoint(hitPoint);
            
            // Handle interaction
            if (vrInput.IsButtonPressed(VRController.Right, EVRButtonId.k_EButton_SteamVR_Trigger))
            {
                SelectInventorySlot(slotIndex);
            }
        }
    }
}
```

### Laser Pointer

```csharp
public class VRLaserPointer
{
    public void DrawPointer(Vector3 start, Vector3 direction)
    {
        const float pointerLength = 10.0f;
        Vector3 end = start + direction * pointerLength;
        
        // Draw laser beam
        DrawLine3D(start, end, Color.Cyan, 0.01f);
        
        // Draw hit indicator if pointing at UI
        if (RaycastAgainstUI(start, direction, out Vector3 hitPoint))
        {
            DrawSphere(hitPoint, 0.05f, Color.Yellow);
        }
    }
}
```

## 3. Advanced Movement Systems

### Teleport with Arc Visualization

```csharp
public class VRTeleportSystem
{
    private List<Vector3> arcPoints = new List<Vector3>();
    private Vector3 targetPosition;
    private bool isAiming;
    
    public void Update()
    {
        Vector2 touchpad = vrInput.GetTouchpadAxis(VRController.Left);
        
        if (touchpad.Length() > 0.3f && vrInput.IsButtonTouched(VRController.Left, EVRButtonId.k_EButton_SteamVR_Touchpad))
        {
            isAiming = true;
            CalculateTeleportArc(touchpad);
            DrawTeleportArc();
        }
        else if (isAiming)
        {
            // Execute teleport
            ExecuteTeleport(targetPosition);
            isAiming = false;
        }
    }
    
    private void CalculateTeleportArc(Vector2 direction)
    {
        Vector3 startPos = GetHMDPosition();
        Vector3 velocity = CalculateVelocityFromInput(direction);
        
        arcPoints.Clear();
        const float gravity = 9.8f;
        const float timeStep = 0.1f;
        
        Vector3 currentPos = startPos;
        Vector3 currentVel = velocity;
        
        // Simulate arc physics
        for (float t = 0; t < 3.0f; t += timeStep)
        {
            arcPoints.Add(currentPos);
            
            currentVel.Y -= gravity * timeStep;
            currentPos += currentVel * timeStep;
            
            // Check if hit ground
            if (IsValidTeleportLocation(currentPos))
            {
                targetPosition = currentPos;
                break;
            }
        }
    }
    
    private void DrawTeleportArc()
    {
        Color arcColor = IsValidTeleportLocation(targetPosition) ? Color.Green : Color.Red;
        
        for (int i = 0; i < arcPoints.Count - 1; i++)
        {
            DrawLine3D(arcPoints[i], arcPoints[i + 1], arcColor, 0.02f);
        }
        
        // Draw landing indicator
        if (IsValidTeleportLocation(targetPosition))
        {
            DrawCircle3D(targetPosition, 0.5f, Color.Green);
        }
    }
}
```

### Smooth Locomotion with Comfort Options

```csharp
public class VRSmoothLocomotion
{
    private float comfortVignetteIntensity = 0.0f;
    
    public void UpdateMovement()
    {
        Vector2 thumbstick = vrInput.GetTouchpadAxis(VRController.Left);
        
        if (thumbstick.Length() > 0.1f)
        {
            // Calculate movement direction
            Vector3 headForward = GetHMDForward();
            headForward.Y = 0; // Keep on horizontal plane
            headForward.Normalize();
            
            Vector3 headRight = Vector3.Cross(Vector3.Up, headForward);
            
            Vector3 moveDirection = headForward * thumbstick.Y + headRight * thumbstick.X;
            
            // Apply movement
            float speed = config.MovementSpeed * Game1.player.movementSpeed;
            Game1.player.position += moveDirection * speed * Time.deltaTime;
            
            // Update comfort vignette
            if (config.ComfortVignette)
            {
                comfortVignetteIntensity = Mathf.Lerp(comfortVignetteIntensity, 0.5f, 5.0f * Time.deltaTime);
            }
        }
        else
        {
            // Fade out vignette
            comfortVignetteIntensity = Mathf.Lerp(comfortVignetteIntensity, 0.0f, 3.0f * Time.deltaTime);
        }
    }
    
    public void RenderComfortVignette(SpriteBatch spriteBatch)
    {
        if (comfortVignetteIntensity > 0.01f)
        {
            DrawVignette(spriteBatch, Color.Black * comfortVignetteIntensity);
        }
    }
}
```

## 4. Hand-Based Tool Usage

### Virtual Hand with Tool Attachment

```csharp
public class VRHandTool
{
    private Model currentToolModel;
    
    public void RenderToolInHand()
    {
        // Get dominant hand controller
        VRController hand = config.DominantHand == "Right" ? VRController.Right : VRController.Left;
        Vector3 handPos = hand == VRController.Right ? vrInput.RightControllerPosition : vrInput.LeftControllerPosition;
        Quaternion handRot = hand == VRController.Right ? vrInput.RightControllerRotation : vrInput.LeftControllerRotation;
        
        // Load current tool model
        LoadToolModel(Game1.player.CurrentTool);
        
        // Position tool at hand
        Matrix toolTransform = Matrix.CreateFromQuaternion(handRot) * Matrix.CreateTranslation(handPos);
        
        // Apply tool-specific offset (e.g., handle position)
        toolTransform *= GetToolHandOffset(Game1.player.CurrentTool);
        
        // Render 3D tool model
        RenderModel(currentToolModel, toolTransform);
    }
    
    public void HandleToolUse()
    {
        VRController hand = config.DominantHand == "Right" ? VRController.Right : VRController.Left;
        
        if (vrInput.GetTriggerAxis(hand) > 0.8f)
        {
            // Trigger tool animation
            Vector3 handPos = hand == VRController.Right ? vrInput.RightControllerPosition : vrInput.LeftControllerPosition;
            Vector3 forward = GetControllerForward(hand);
            
            // Cast ray to determine use target
            if (RaycastForToolTarget(handPos, forward, out Vector3 targetPos))
            {
                // Use tool at target
                UseToolAtPosition(targetPos);
                
                // Haptic feedback
                vrInput.TriggerHapticPulse(hand, 2000);
            }
        }
    }
}
```

## 5. Performance Optimization

### Dynamic Resolution Scaling

```csharp
public class VRPerformanceManager
{
    private float targetFrameTime = 11.1f; // 90 FPS
    private float currentScale = 1.0f;
    
    public void UpdateDynamicResolution()
    {
        float frameTime = GetLastFrameTime();
        
        if (frameTime > targetFrameTime * 1.1f)
        {
            // Reduce resolution
            currentScale = Math.Max(0.5f, currentScale - 0.05f);
        }
        else if (frameTime < targetFrameTime * 0.9f)
        {
            // Increase resolution
            currentScale = Math.Min(1.0f, currentScale + 0.02f);
        }
        
        // Update render target sizes
        UpdateRenderTargetSize((int)(renderWidth * currentScale), (int)(renderHeight * currentScale));
    }
}
```

### Foveated Rendering (if supported)

```csharp
public class VRFoveatedRenderer
{
    public void SetupFoveatedRendering()
    {
        if (SupportsVariableRateShading())
        {
            // Set high quality at center of vision
            SetShadingRate(ShadingRate.X1, new Rectangle(centerX - 400, centerY - 400, 800, 800));
            
            // Lower quality at periphery
            SetShadingRate(ShadingRate.X2, peripheryRegion);
            
            // Lowest quality at edges
            SetShadingRate(ShadingRate.X4, edgeRegion);
        }
    }
}
```

## 6. Social Features - Multiplayer VR

```csharp
public class VRMultiplayerSync
{
    public void BroadcastVRPose()
    {
        if (Game1.IsMultiplayer)
        {
            // Send VR pose data to other players
            var poseData = new VRPoseData
            {
                HeadPosition = GetHMDPosition(),
                HeadRotation = GetHMDRotation(),
                LeftHandPosition = vrInput.LeftControllerPosition,
                RightHandPosition = vrInput.RightControllerPosition
            };
            
            SendToAllPlayers(poseData);
        }
    }
    
    public void RenderOtherPlayersVR()
    {
        foreach (var farmer in Game1.otherFarmers.Values)
        {
            if (farmer.HasVRData())
            {
                // Render their avatar with VR pose
                RenderVRAvatar(farmer.VRPoseData);
            }
        }
    }
}
```

## 7. Accessibility Features

### Height Adjustment for Seated Play

```csharp
public void ApplySeatedMode()
{
    if (config.SeatedMode)
    {
        Vector3 hmdPosition = GetHMDPosition();
        hmdPosition.Y += config.CameraHeightOffset; // Add virtual height
        ApplyVirtualPosition(hmdPosition);
    }
}
```

### One-Handed Mode

```csharp
public void EnableOneHandedMode()
{
    // Map both hand functions to single controller
    VRController activeHand = config.DominantHand == "Right" ? VRController.Right : VRController.Left;
    
    // Touchpad quadrants for different functions
    Vector2 touchpad = vrInput.GetTouchpadAxis(activeHand);
    
    if (touchpad.Y > 0.5f) // Top
        HandleMovement();
    else if (touchpad.Y < -0.5f) // Bottom
        HandleToolUse();
    else if (touchpad.X > 0.5f) // Right
        HandleInventoryToggle();
    else if (touchpad.X < -0.5f) // Left
        HandleMenuToggle();
}
```

## Testing Recommendations

1. **Motion Sickness Testing**: Test with various movement speeds and comfort settings
2. **Performance Testing**: Monitor frame times on minimum spec hardware
3. **Interaction Testing**: Verify all game actions work with VR controls
4. **Accessibility Testing**: Test seated mode, one-handed mode, various heights
5. **Long Session Testing**: Play for extended periods to identify ergonomic issues

## Future Enhancements

- Eye tracking integration for foveated rendering
- Hand tracking (controller-free)
- Mixed reality passthrough for AR features
- Voice commands
- Gesture recognition
- Customizable control schemes
- VR-specific mini-games
- Social VR lobby system
