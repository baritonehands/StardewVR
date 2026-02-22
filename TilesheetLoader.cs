using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using StardewValley;
using StardewModdingAPI;

namespace StardewVR
{
    /// <summary>
    /// Loads and manages tilesheet textures for 3D rendering
    /// </summary>
    public class TilesheetLoader
    {
        private readonly IMonitor monitor;
        private readonly IModHelper helper;
        private Dictionary<string, Texture2D> loadedTilesheets = new Dictionary<string, Texture2D>();
        private Dictionary<string, byte[]> tilesheetPixelData = new Dictionary<string, byte[]>();
        private Dictionary<string, byte[]> tileCache = new Dictionary<string, byte[]>(); // Cache extracted tiles
        
        public TilesheetLoader(IMonitor monitor, IModHelper helper)
        {
            this.monitor = monitor;
            this.helper = helper;
        }
        
        /// <summary>
        /// Load a tilesheet by name and extract pixel data
        /// </summary>
        public bool LoadTilesheet(string tilesheetPath)
        {
            if (tilesheetPixelData.ContainsKey(tilesheetPath))
                return true; // Already loaded
            
            try
            {
                // Use SMAPI's content loader
                Texture2D texture = helper.GameContent.Load<Texture2D>(tilesheetPath);
                
                if (texture == null)
                {
                    this.monitor.Log($"Failed to load tilesheet: {tilesheetPath}", LogLevel.Error);
                    return false;
                }
                
                // Extract pixel data
                int width = texture.Width;
                int height = texture.Height;
                Color[] colorData = new Color[width * height];
                texture.GetData(colorData);
                
                this.monitor.Log($"Loaded tilesheet: {tilesheetPath} - Texture is {width}x{height} pixels", LogLevel.Info);
                
                // Convert to BGRA byte array for our renderer
                byte[] pixels = new byte[width * height * 4];
                for (int i = 0; i < colorData.Length; i++)
                {
                    pixels[i * 4 + 0] = colorData[i].B; // B
                    pixels[i * 4 + 1] = colorData[i].G; // G
                    pixels[i * 4 + 2] = colorData[i].R; // R
                    pixels[i * 4 + 3] = colorData[i].A; // A
                }
                
                loadedTilesheets[tilesheetPath] = texture;
                tilesheetPixelData[tilesheetPath] = pixels;
                
                this.monitor.Log($"Loaded tilesheet: {tilesheetPath} ({width}x{height})", LogLevel.Info);
                return true;
            }
            catch (Exception ex)
            {
                this.monitor.Log($"Error loading tilesheet {tilesheetPath}: {ex.Message}", LogLevel.Error);
                return false;
            }
        }
        
        /// <summary>
        /// Extract a single tile's pixel data from a tilesheet
        /// </summary>
        public byte[] GetTilePixels(string tilesheetName, int tileIndex, int tileSize = 64)
        {
            // Check cache first
            string cacheKey = $"{tilesheetName}_{tileIndex}";
            if (tileCache.ContainsKey(cacheKey))
                return tileCache[cacheKey];
            
            if (!tilesheetPixelData.ContainsKey(tilesheetName))
            {
                this.monitor.Log($"Tilesheet not loaded: {tilesheetName}", LogLevel.Warn);
                return null;
            }
            
            var texture = loadedTilesheets[tilesheetName];
            var pixels = tilesheetPixelData[tilesheetName];
            
            // Calculate tile position in tilesheet
            int tilesPerRow = texture.Width / tileSize;
            int tileX = (tileIndex % tilesPerRow) * tileSize;
            int tileY = (tileIndex / tilesPerRow) * tileSize;
            
            // Debug first few extractions
            if (tileCache.Count < 5)
            {
                this.monitor.Log($"Extracting tile {tileIndex} from {tilesheetName}: sheet={texture.Width}x{texture.Height}, tileSize={tileSize}x{tileSize}, tilesPerRow={tilesPerRow}, tilePos=({tileX},{tileY})", LogLevel.Info);
            }
            
            // Also debug specific problematic tiles
            if (tilesheetName.Contains("farmhouse") && (tileIndex == 64 || tileIndex == 0))
            {
                this.monitor.Log($"FARMHOUSE tile {tileIndex}: sheet={texture.Width}x{texture.Height}, tilesPerRow={tilesPerRow}, extracting from ({tileX},{tileY})", LogLevel.Info);
            }
            
            // Check if tile position is valid
            if (tileX + tileSize > texture.Width || tileY + tileSize > texture.Height)
            {
                this.monitor.Log($"Tile {tileIndex} out of bounds: ({tileX},{tileY}) in {texture.Width}x{texture.Height}", LogLevel.Warn);
                return null;
            }
            
            // Extract tile pixels
            byte[] tilePixels = new byte[tileSize * tileSize * 4];
            
            for (int y = 0; y < tileSize; y++)
            {
                for (int x = 0; x < tileSize; x++)
                {
                    int srcX = tileX + x;
                    int srcY = tileY + y;
                    int srcIdx = (srcY * texture.Width + srcX) * 4;
                    int dstIdx = (y * tileSize + x) * 4;
                    
                    if (srcIdx + 3 < pixels.Length && dstIdx + 3 < tilePixels.Length)
                    {
                        tilePixels[dstIdx + 0] = pixels[srcIdx + 0]; // B
                        tilePixels[dstIdx + 1] = pixels[srcIdx + 1]; // G
                        tilePixels[dstIdx + 2] = pixels[srcIdx + 2]; // R
                        tilePixels[dstIdx + 3] = pixels[srcIdx + 3]; // A
                    }
                }
            }
            
            // Cache for next time
            tileCache[cacheKey] = tilePixels;
            
            return tilePixels;
        }
        
        /// <summary>
        /// Get tilesheet dimensions
        /// </summary>
        public (int width, int height) GetTilesheetSize(string tilesheetName)
        {
            if (loadedTilesheets.ContainsKey(tilesheetName))
            {
                var tex = loadedTilesheets[tilesheetName];
                return (tex.Width, tex.Height);
            }
            return (0, 0);
        }
    }
}