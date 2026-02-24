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
        private float cameraRoll = 0.0f; // Counter-rotation for VR roll
        
        // Projection settings
        private float fov = MathHelper.PiOver2; // 90 degrees - wider FOV to see more tiles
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
            this.lastProjectedCount = 0; // Reset counter
            this.totalPixelsDrawn = 0; // Reset pixel counter
        }
        
        public void SetCamera(Vector3 position, Vector3 target)
        {
            this.cameraPosition = position;
            this.cameraTarget = target;
        }
        
        public void SetCameraRoll(float roll)
        {
            this.cameraRoll = roll;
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
            
            // CRITICAL: Handle the special case when looking straight up or down
            Vector3 worldUp = new Vector3(0, 1, 0);
            Vector3 right;
            
            // If forward is parallel to worldUp, use a different reference vector
            float upDot = Math.Abs(Vector3.Dot(forward, worldUp));
            if (upDot > 0.999f) // Nearly parallel (looking straight up or down)
            {
                // Use forward direction (Z axis) as reference instead
                Vector3 worldForward = new Vector3(0, 0, -1);
                right = Vector3.Normalize(Vector3.Cross(forward, worldForward));
            }
            else
            {
                // Normal case
                right = Vector3.Normalize(Vector3.Cross(forward, worldUp));
            }
            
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
        /// Draw a 3D quad (4 corners) properly rasterized
        /// </summary>
        public void DrawQuad3D(Vector3 bottomLeft, Vector3 bottomRight, Vector3 topRight, Vector3 topLeft, byte r, byte g, byte b)
        {
            // Project all 4 corners
            bool blOk = Project3DToScreen(bottomLeft, out Vector2 blScreen);
            bool brOk = Project3DToScreen(bottomRight, out Vector2 brScreen);
            bool trOk = Project3DToScreen(topRight, out Vector2 trScreen);
            bool tlOk = Project3DToScreen(topLeft, out Vector2 tlScreen);
            
            if (!blOk || !brOk || !trOk || !tlOk)
            {
                return; // One or more corners not visible
            }
            
            lastProjectedCount++;
            
            // Log first quad for debugging
            if (lastProjectedCount == 1)
            {
                debugFirstQuad = $"Quad screen coords: BL({blScreen.X:F1},{blScreen.Y:F1}) BR({brScreen.X:F1},{brScreen.Y:F1}) TR({trScreen.X:F1},{trScreen.Y:F1}) TL({tlScreen.X:F1},{tlScreen.Y:F1})";
            }
            
            // Rasterize as two triangles: (BL, BR, TR) and (BL, TR, TL)
            DrawTriangle(blScreen, brScreen, trScreen, r, g, b);
            DrawTriangle(blScreen, trScreen, tlScreen, r, g, b);
        }
        
        public string debugFirstQuad = "";
        
        public string GetDebugInfo()
        {
            return debugFirstQuad;
        }
        
        /// <summary>
        /// Draw a filled triangle using scanline rasterization
        /// </summary>
        private void DrawTriangle(Vector2 v0, Vector2 v1, Vector2 v2, byte r, byte g, byte b)
        {
            // Sort vertices by Y coordinate (v0.Y <= v1.Y <= v2.Y)
            if (v0.Y > v1.Y) { var temp = v0; v0 = v1; v1 = temp; }
            if (v0.Y > v2.Y) { var temp = v0; v0 = v2; v2 = temp; }
            if (v1.Y > v2.Y) { var temp = v1; v1 = v2; v2 = temp; }
            
            // Degenerate triangle (all points collinear)
            if (Math.Abs(v0.Y - v2.Y) < 0.01f) return;
            
            // Scan from top to bottom
            int minY = Math.Max(0, (int)Math.Ceiling(v0.Y));
            int maxY = Math.Min(height - 1, (int)Math.Floor(v2.Y));
            
            if (minY > maxY) return; // No scanlines to draw
            
            int pixelsDrawn = 0;
            for (int y = minY; y <= maxY; y++)
            {
                float t = (y - v0.Y) / (v2.Y - v0.Y);
                float x02 = v0.X + t * (v2.X - v0.X);
                
                float x01_12;
                if (y < v1.Y)
                {
                    // Top half: interpolate from v0 to v1
                    if (Math.Abs(v1.Y - v0.Y) < 0.0001f) continue;
                    float t01 = (y - v0.Y) / (v1.Y - v0.Y);
                    x01_12 = v0.X + t01 * (v1.X - v0.X);
                }
                else
                {
                    // Bottom half: interpolate from v1 to v2
                    if (Math.Abs(v2.Y - v1.Y) < 0.0001f) continue;
                    float t12 = (y - v1.Y) / (v2.Y - v1.Y);
                    x01_12 = v1.X + t12 * (v2.X - v1.X);
                }
                
                int xMin = (int)Math.Min(x02, x01_12);
                int xMax = (int)Math.Max(x02, x01_12);
                
                xMin = Math.Max(0, xMin);
                xMax = Math.Min(width - 1, xMax);
                
                // Draw horizontal line
                for (int x = xMin; x <= xMax; x++)
                {
                    int idx = (y * width + x) * 4;
                    if (idx >= 0 && idx + 3 < pixelBuffer.Length)
                    {
                        pixelBuffer[idx + 0] = b;
                        pixelBuffer[idx + 1] = g;
                        pixelBuffer[idx + 2] = r;
                        pixelBuffer[idx + 3] = 255;
                        pixelsDrawn++;
                    }
                }
            }
            
            totalPixelsDrawn += pixelsDrawn;
        }
        
        private int totalPixelsDrawn = 0;
        
        public int GetTotalPixelsDrawn()
        {
            return totalPixelsDrawn;
        }
        
        /// <summary>
        /// Render a floor tile in 3D with texture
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
        
        /// <summary>
        /// Render a floor tile with texture
        /// </summary>
        public void RenderFloorTileTextured(Vector3 position, float size, byte[] tileTexture, int tileSize = 64)
        {
            // Create quad corners
            Vector3 bl = position;
            Vector3 br = position + new Vector3(size, 0, 0);
            Vector3 tr = position + new Vector3(size, 0, -size);
            Vector3 tl = position + new Vector3(0, 0, -size);
            
            DrawQuad3DTextured(bl, br, tr, tl, tileTexture, tileSize);
        }
        
        /// <summary>
        /// Draw a textured 3D quad
        /// </summary>
        private void DrawQuad3DTextured(Vector3 bottomLeft, Vector3 bottomRight, Vector3 topRight, Vector3 topLeft, 
                                        byte[] texture, int texSize)
        {
            // Project all 4 corners
            bool blOk = Project3DToScreen(bottomLeft, out Vector2 blScreen);
            bool brOk = Project3DToScreen(bottomRight, out Vector2 brScreen);
            bool trOk = Project3DToScreen(topRight, out Vector2 trScreen);
            bool tlOk = Project3DToScreen(topLeft, out Vector2 tlScreen);
            
            if (!blOk || !brOk || !trOk || !tlOk)
                return;
            
            lastProjectedCount++;
            
            // Rasterize with texture (both U and V flipped for correct orientation)
            DrawTriangleTextured(blScreen, brScreen, trScreen, texture, texSize,
                                new Vector2(1, 0), new Vector2(0, 0), new Vector2(0, 1));
            DrawTriangleTextured(blScreen, trScreen, tlScreen, texture, texSize,
                                new Vector2(1, 0), new Vector2(0, 1), new Vector2(1, 1));
        }
        
        /// <summary>
        /// Draw textured triangle with UV coordinates
        /// </summary>
        private void DrawTriangleTextured(Vector2 v0, Vector2 v1, Vector2 v2, byte[] texture, int texSize,
                                         Vector2 uv0, Vector2 uv1, Vector2 uv2)
        {
            // Sort vertices by Y
            if (v0.Y > v1.Y) { var t = v0; v0 = v1; v1 = t; var tu = uv0; uv0 = uv1; uv1 = tu; }
            if (v0.Y > v2.Y) { var t = v0; v0 = v2; v2 = t; var tu = uv0; uv0 = uv2; uv2 = tu; }
            if (v1.Y > v2.Y) { var t = v1; v1 = v2; v2 = t; var tu = uv1; uv1 = uv2; uv2 = tu; }
            
            if (Math.Abs(v0.Y - v2.Y) < 0.01f) return;
            
            int minY = Math.Max(0, (int)Math.Ceiling(v0.Y));
            int maxY = Math.Min(height - 1, (int)Math.Floor(v2.Y));
            
            if (minY > maxY) return;
            
            for (int y = minY; y <= maxY; y++)
            {
                float t = (y - v0.Y) / (v2.Y - v0.Y);
                float x02 = v0.X + t * (v2.X - v0.X);
                Vector2 uv02 = uv0 + (uv2 - uv0) * t;
                
                float x01_12;
                Vector2 uv01_12;
                
                if (y < v1.Y && Math.Abs(v1.Y - v0.Y) > 0.0001f)
                {
                    float t01 = (y - v0.Y) / (v1.Y - v0.Y);
                    x01_12 = v0.X + t01 * (v1.X - v0.X);
                    uv01_12 = uv0 + (uv1 - uv0) * t01;
                }
                else if (Math.Abs(v2.Y - v1.Y) > 0.0001f)
                {
                    float t12 = (y - v1.Y) / (v2.Y - v1.Y);
                    x01_12 = v1.X + t12 * (v2.X - v1.X);
                    uv01_12 = uv1 + (uv2 - uv1) * t12;
                }
                else
                    continue;
                
                int xMin = (int)Math.Min(x02, x01_12);
                int xMax = (int)Math.Max(x02, x01_12);
                
                xMin = Math.Max(0, xMin);
                xMax = Math.Min(width - 1, xMax);
                
                for (int x = xMin; x <= xMax; x++)
                {
                    // Interpolate UV
                    float lerpT = (xMax - xMin) > 0 ? (x - xMin) / (float)(xMax - xMin) : 0;
                    Vector2 uv = x02 < x01_12 ? 
                        uv02 + (uv01_12 - uv02) * lerpT : 
                        uv01_12 + (uv02 - uv01_12) * lerpT;
                    
                    // Sample texture
                    int texX = (int)(uv.X * texSize) % texSize;
                    int texY = (int)(uv.Y * texSize) % texSize;
                    int texIdx = (texY * texSize + texX) * 4;
                    
                    if (texIdx + 3 < texture.Length)
                    {
                        // Get pixel color
                        byte b = texture[texIdx + 0];
                        byte g = texture[texIdx + 1];
                        byte r = texture[texIdx + 2];
                        byte a = texture[texIdx + 3];
                        
                        // Skip transparent pixels:
                        // 1. If alpha is 0 (fully transparent)
                        // 2. If RGB is pure black (0,0,0) - Stardew uses this for transparency
                        if (a == 0 || (r == 0 && g == 0 && b == 0))
                            continue;
                        
                        int idx = (y * width + x) * 4;
                        if (idx >= 0 && idx + 3 < pixelBuffer.Length)
                        {
                            pixelBuffer[idx + 0] = b;
                            pixelBuffer[idx + 1] = g;
                            pixelBuffer[idx + 2] = r;
                            pixelBuffer[idx + 3] = a;
                            totalPixelsDrawn++;
                        }
                    }
                }
            }
        }
        
        public int GetLastProjectedCount()
        {
            return lastProjectedCount;
        }
        
        private int lastProjectedCount = 0;
        
        /// <summary>
        /// Apply roll counter-rotation to the entire rendered image
        /// </summary>
        public void ApplyRollCorrection()
        {
            if (Math.Abs(cameraRoll) < 0.001f)
                return; // No roll to correct
            
            // Create a temporary buffer for the rotated image
            byte[] rotatedBuffer = new byte[pixelBuffer.Length];
            Array.Copy(pixelBuffer, rotatedBuffer, pixelBuffer.Length);
            
            float centerX = width / 2.0f;
            float centerY = height / 2.0f;
            float cos = (float)Math.Cos(cameraRoll); // POSITIVE roll (inverted from before)
            float sin = (float)Math.Sin(cameraRoll);
            
            // Clear original buffer
            for (int i = 0; i < pixelBuffer.Length; i++)
                pixelBuffer[i] = 0;
            
            // For each pixel in the rotated output
            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    // Transform to center
                    float dx = x - centerX;
                    float dy = y - centerY;
                    
                    // Rotate backwards to find source pixel
                    float srcX = dx * cos + dy * sin + centerX;
                    float srcY = -dx * sin + dy * cos + centerY;
                    
                    int srcXi = (int)srcX;
                    int srcYi = (int)srcY;
                    
                    // Copy pixel if source is in bounds
                    if (srcXi >= 0 && srcXi < width && srcYi >= 0 && srcYi < height)
                    {
                        int srcIdx = (srcYi * width + srcXi) * 4;
                        int dstIdx = (y * width + x) * 4;
                        
                        if (srcIdx + 3 < rotatedBuffer.Length && dstIdx + 3 < pixelBuffer.Length)
                        {
                            pixelBuffer[dstIdx + 0] = rotatedBuffer[srcIdx + 0];
                            pixelBuffer[dstIdx + 1] = rotatedBuffer[srcIdx + 1];
                            pixelBuffer[dstIdx + 2] = rotatedBuffer[srcIdx + 2];
                            pixelBuffer[dstIdx + 3] = rotatedBuffer[srcIdx + 3];
                        }
                    }
                }
            }
        }
    }
}