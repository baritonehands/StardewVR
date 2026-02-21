using System;
using Microsoft.Xna.Framework;
using StardewModdingAPI;

namespace StardewVR
{
    /// <summary>
    /// Simple software 3D renderer - projects 3D geometry to 2D pixels
    /// </summary>
    public class SoftwareRenderer
    {
        private readonly IMonitor monitor;
        private byte[] pixelBuffer;
        private int width;
        private int height;
        
        // Camera
        private Vector3 cameraPosition;
        private Vector3 cameraTarget;
        private Vector3 cameraUp = Vector3.Up;
        
        // Projection settings
        private float fov = MathHelper.PiOver4; // 45 degrees
        private float nearPlane = 0.1f;
        private float farPlane = 100.0f;
        
        public SoftwareRenderer(IMonitor monitor)
        {
            this.monitor = monitor;
        }
        
        public void Initialize(int width, int height, byte[] pixelBuffer)
        {
            this.width = width;
            this.height = height;
            this.pixelBuffer = pixelBuffer;
        }
        
        public void SetCamera(Vector3 position, Vector3 target)
        {
            this.cameraPosition = position;
            this.cameraTarget = target;
        }
        
        /// <summary>
        /// Clear the pixel buffer to a color
        /// </summary>
        public void Clear(byte r, byte g, byte b)
        {
            for (int i = 0; i < pixelBuffer.Length; i += 4)
            {
                pixelBuffer[i + 0] = b;  // Swap: B goes first
                pixelBuffer[i + 1] = g;  // G stays
                pixelBuffer[i + 2] = r;  // Swap: R goes last
                pixelBuffer[i + 3] = 255;
            }
        }
        
        /// <summary>
        /// Project a 3D point to 2D screen coordinates
        /// Returns false if point is behind camera or outside view
        /// </summary>
        public bool Project3DToScreen(Vector3 worldPos, out Vector2 screenPos)
        {
            // Build view matrix (camera transform)
            Vector3 forward = Vector3.Normalize(cameraTarget - cameraPosition);
            
            // CRITICAL: Always use world up (0,1,0) to prevent roll
            // This keeps the world level even when the VR headset tilts left/right
            Vector3 worldUp = new Vector3(0, 1, 0);
            Vector3 right = Vector3.Normalize(Vector3.Cross(forward, worldUp));
            Vector3 up = Vector3.Cross(right, forward); // Recalculate to ensure orthogonality
            
            // Transform to camera space (world -> camera)
            Vector3 relativePos = worldPos - cameraPosition;
            float x = Vector3.Dot(relativePos, right);
            float y = Vector3.Dot(relativePos, up);
            float z = Vector3.Dot(relativePos, forward);
            
            // Check if behind camera
            if (z < nearPlane)
            {
                screenPos = Vector2.Zero;
                return false;
            }
            
            // Perspective projection
            float aspectRatio = (float)width / height;
            float tanHalfFov = (float)Math.Tan(fov / 2.0f);
            
            float projX = x / (z * tanHalfFov * aspectRatio);
            float projY = y / (z * tanHalfFov);
            
            // Convert to screen space (0,0 is top-left)
            screenPos.X = (projX * 0.5f + 0.5f) * width;
            screenPos.Y = (-projY * 0.5f + 0.5f) * height; // Flip Y
            
            // Check if on screen (allow some margin for partially visible quads)
            if (screenPos.X < -100 || screenPos.X >= width + 100 || screenPos.Y < -100 || screenPos.Y >= height + 100)
                return false;
            
            return true;
        }
        
        /// <summary>
        /// Draw a filled rectangle (for testing)
        /// </summary>
        public void DrawRect(int x, int y, int w, int h, byte r, byte g, byte b)
        {
            for (int dy = 0; dy < h; dy++)
            {
                for (int dx = 0; dx < w; dx++)
                {
                    int px = x + dx;
                    int py = y + dy;
                    
                    if (px >= 0 && px < width && py >= 0 && py < height)
                    {
                        int idx = (py * width + px) * 4;
                        if (idx + 3 < pixelBuffer.Length)
                        {
                            pixelBuffer[idx + 0] = b;  // Swap: B goes first
                            pixelBuffer[idx + 1] = g;  // G stays
                            pixelBuffer[idx + 2] = r;  // Swap: R goes last
                            pixelBuffer[idx + 3] = 255;
                        }
                    }
                }
            }
        }
        
        /// <summary>
        /// Draw a 3D quad (4 corners) as a filled rectangle
        /// </summary>
        public void DrawQuad3D(Vector3 bottomLeft, Vector3 bottomRight, Vector3 topRight, Vector3 topLeft, byte r, byte g, byte b)
        {
            // Project all 4 corners
            if (!Project3DToScreen(bottomLeft, out Vector2 blScreen)) return;
            if (!Project3DToScreen(bottomRight, out Vector2 brScreen)) return;
            if (!Project3DToScreen(topRight, out Vector2 trScreen)) return;
            if (!Project3DToScreen(topLeft, out Vector2 tlScreen)) return;
            
            // Find bounding box
            float minX = Math.Min(Math.Min(blScreen.X, brScreen.X), Math.Min(trScreen.X, tlScreen.X));
            float maxX = Math.Max(Math.Max(blScreen.X, brScreen.X), Math.Max(trScreen.X, tlScreen.X));
            float minY = Math.Min(Math.Min(blScreen.Y, brScreen.Y), Math.Min(trScreen.Y, tlScreen.Y));
            float maxY = Math.Max(Math.Max(blScreen.Y, brScreen.Y), Math.Max(trScreen.Y, tlScreen.Y));
            
            // Draw bounding rectangle (simplified - not actually rasterizing the quad properly)
            int x = (int)minX;
            int y = (int)minY;
            int w = (int)(maxX - minX);
            int h = (int)(maxY - minY);
            
            DrawRect(x, y, w, h, r, g, b);
        }
        
        /// <summary>
        /// Render a floor tile in 3D
        /// </summary>
        public void RenderFloorTile(Vector3 position, float size, byte r, byte g, byte b)
        {
            // Create quad corners
            Vector3 bl = position;
            Vector3 br = position + new Vector3(size, 0, 0);
            Vector3 tr = position + new Vector3(size, 0, -size);
            Vector3 tl = position + new Vector3(0, 0, -size);
            
            DrawQuad3D(bl, br, tr, tl, r, g, b);
        }
    }
}