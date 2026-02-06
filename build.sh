#!/bin/bash

# Stardew Valley VR Mod Build Script

echo "Building Stardew Valley VR Mod..."

# Check if .NET SDK is installed
if ! command -v dotnet &> /dev/null
then
    echo "Error: .NET SDK not found. Please install .NET 6.0 SDK or later."
    exit 1
fi

# Check if openvr_api.dll exists
if [ ! -f "lib/openvr_api.dll" ]; then
    echo "Warning: openvr_api.dll not found in lib/ folder."
    echo "Please download it from: https://github.com/ValveSoftware/openvr"
    echo "And place it in the lib/ directory before building."
    exit 1
fi

# Clean previous builds
echo "Cleaning previous builds..."
dotnet clean

# Build the project
echo "Building project..."
dotnet build --configuration Release

if [ $? -eq 0 ]; then
    echo ""
    echo "✓ Build successful!"
    echo ""
    echo "Installation instructions:"
    echo "1. Copy the contents of bin/Release/net6.0/ to:"
    echo "   <Stardew Valley>/Mods/StardewVR/"
    echo ""
    echo "2. Ensure the following files are present:"
    echo "   - StardewVR.dll"
    echo "   - manifest.json"
    echo "   - openvr_api.dll"
    echo ""
    echo "3. Launch Stardew Valley through SMAPI"
    echo "4. Press F9 in-game to toggle VR mode"
else
    echo ""
    echo "✗ Build failed. Please check error messages above."
    exit 1
fi
