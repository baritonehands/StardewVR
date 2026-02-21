using System;
using System.Collections.Generic;
using StardewModdingAPI;
using StardewValley;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace StardewVR
{
    /// <summary>
    /// Handles conversion of 2D Stardew Valley world to 3D VR geometry
    /// </summary>
    public unsafe class VRWorld3D
    {
        private readonly IMonitor monitor;
        
        // Simple vertex structure for 3D quads
        public struct Vertex3D
        {
            public Vector3 Position;
            public Vector2 TexCoord;
        }
        
        // Represents a 3D floor tile
        public struct FloorTile
        {
            public Vector3 Position;      // World position (X, Y=0, Z)
            public int TileIndex;         // Which tile from the tilesheet
            public string TileSheetName;  // Which tilesheet to use
        }
        
        private List<FloorTile> floorTiles = new List<FloorTile>();
        
        public VRWorld3D(IMonitor monitor)
        {
            this.monitor = monitor;
        }
        
        /// <summary>
        /// Build 3D geometry for a larger area around the player
        /// </summary>
        public void BuildSimple3DWorld()
        {
            floorTiles.Clear();
            
            var location = Game1.currentLocation;
            if (location == null)
            {
                this.monitor.Log("No current location to build", LogLevel.Warn);
                return;
            }
            
            // Get player tile position
            var playerPos = Game1.player.Position;
            var playerTile = new Point((int)(playerPos.X / 64), (int)(playerPos.Y / 64));
            
            this.monitor.Log($"Building 3D world around player at ({playerTile.X}, {playerTile.Y})", LogLevel.Info);
            
            // Get the Back layer (floor)
            var backLayer = location.Map.GetLayer("Back");
            if (backLayer == null)
            {
                this.monitor.Log("No Back layer found!", LogLevel.Error);
                return;
            }
            
            // Build a 20x20 grid around player (much larger view!)
            int radius = 10; // 10 tiles in each direction = 20x20 total
            for (int dy = -radius; dy <= radius; dy++)
            {
                for (int dx = -radius; dx <= radius; dx++)
                {
                    int tileX = playerTile.X + dx;
                    int tileY = playerTile.Y + dy;
                    
                    // Check bounds
                    if (tileX < 0 || tileY < 0 || tileX >= backLayer.LayerWidth || tileY >= backLayer.LayerHeight)
                        continue;
                    
                    var tile = backLayer.Tiles[tileX, tileY];
                    if (tile != null)
                    {
                        // Convert tile position to 3D world coordinates
                        // In Stardew: +X is right, +Y is down
                        // In 3D VR: +X is right, +Y is up, +Z is forward
                        // So we map: Stardew X -> VR X, Stardew Y -> VR -Z
                        
                        var worldPos = new Vector3(
                            tileX * 0.64f,  // Each tile is 64 pixels = 0.64 meters in VR
                            0.0f,           // Floor is at Y=0
                            -tileY * 0.64f  // Negative Z because Stardew Y goes down
                        );
                        
                        floorTiles.Add(new FloorTile
                        {
                            Position = worldPos,
                            TileIndex = tile.TileIndex,
                            TileSheetName = tile.TileSheet?.Id ?? "unknown"
                        });
                        
                        this.monitor.Log($"  Tile ({tileX},{tileY}): Index={tile.TileIndex}, Sheet={tile.TileSheet?.Id}, WorldPos=({worldPos.X:F2}, {worldPos.Y:F2}, {worldPos.Z:F2})", LogLevel.Debug);
                    }
                }
            }
            
            this.monitor.Log($"Built {floorTiles.Count} floor tiles", LogLevel.Info);
        }
        
        /// <summary>
        /// Get vertices for rendering the floor tiles
        /// </summary>
        public List<Vertex3D> GetFloorVertices()
        {
            var vertices = new List<Vertex3D>();
            
            foreach (var tile in floorTiles)
            {
                // Create a quad (2 triangles) for each tile
                // Each tile is 0.64m x 0.64m
                float size = 0.64f;
                
                // Quad corners (counter-clockwise for correct facing)
                // Triangle 1: Bottom-left, bottom-right, top-right
                // Triangle 2: Bottom-left, top-right, top-left
                
                Vector3 bl = tile.Position + new Vector3(0, 0, 0);           // Bottom-left
                Vector3 br = tile.Position + new Vector3(size, 0, 0);        // Bottom-right
                Vector3 tr = tile.Position + new Vector3(size, 0, -size);    // Top-right
                Vector3 tl = tile.Position + new Vector3(0, 0, -size);       // Top-left
                
                // Triangle 1
                vertices.Add(new Vertex3D { Position = bl, TexCoord = new Vector2(0, 1) });
                vertices.Add(new Vertex3D { Position = br, TexCoord = new Vector2(1, 1) });
                vertices.Add(new Vertex3D { Position = tr, TexCoord = new Vector2(1, 0) });
                
                // Triangle 2
                vertices.Add(new Vertex3D { Position = bl, TexCoord = new Vector2(0, 1) });
                vertices.Add(new Vertex3D { Position = tr, TexCoord = new Vector2(1, 0) });
                vertices.Add(new Vertex3D { Position = tl, TexCoord = new Vector2(0, 0) });
            }
            
            return vertices;
        }
        
        /// <summary>
        /// Get the camera position and orientation for viewing the 3D world
        /// </summary>
        public (Vector3 position, Vector3 lookAt) GetCameraTransform()
        {
            // Get player position
            var playerPos = Game1.player.Position;
            var playerTile = new Point((int)(playerPos.X / 64), (int)(playerPos.Y / 64));
            
            // Camera position: higher up to see more tiles (like a bird's eye view)
            Vector3 cameraPos = new Vector3(
                playerTile.X * 0.64f,
                8.0f,  // 8 meters above ground (higher to see 20x20 area)
                -playerTile.Y * 0.64f + 5.0f  // 5 meters back
            );
            
            // Look at the player's position
            Vector3 lookAt = new Vector3(
                playerTile.X * 0.64f,
                0.0f,
                -playerTile.Y * 0.64f
            );
            
            return (cameraPos, lookAt);
        }
        
        /// <summary>
        /// Get first-person camera transform with VR head tracking
        /// </summary>
        public (Vector3 position, Vector3 lookAt) GetFirstPersonCameraTransform(float headYaw, float headPitch, float headRoll)
        {
            // Get player position
            var playerPos = Game1.player.Position;
            
            // Camera at player's eye level (standing height ~1.6m)
            Vector3 cameraPos = new Vector3(
                (playerPos.X / 64.0f) * 0.64f,
                1.6f,  // Eye level
                -(playerPos.Y / 64.0f) * 0.64f
            );
            
            // Calculate look direction from head rotation
            // Use yaw (left/right) AND pitch (up/down)
            // The world stays level because our camera Up vector is always (0,1,0)
            float lookDist = 5.0f;
            
            // Apply both yaw and pitch to look direction
            Vector3 lookDirection = new Vector3(
                (float)Math.Sin(headYaw) * (float)Math.Cos(headPitch),    // X: left/right
                (float)Math.Sin(headPitch),                                // Y: up/down (pitch)
                -(float)Math.Cos(headYaw) * (float)Math.Cos(headPitch)   // Z: forward/back
            );
            
            Vector3 lookAt = cameraPos + lookDirection * lookDist;
            
            return (cameraPos, lookAt);
        }
    }
}