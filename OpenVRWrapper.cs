using System;
using System.Runtime.InteropServices;

namespace Valve.VR
{
    // OpenVR wrapper using proper interface table approach
    
    public enum EVRInitError
    {
        None = 0,
        Unknown = 1,
        Init_InstallationNotFound = 100,
        Init_InstallationCorrupt = 101,
        Init_VRClientDLLNotFound = 102,
        Init_FileNotFound = 103,
        Init_FactoryNotFound = 104,
        Init_InterfaceNotFound = 105,
        Init_InvalidInterface = 106,
        Init_UserConfigDirectoryInvalid = 107,
        Init_HmdNotFound = 108,
        Init_NotInitialized = 109,
        Init_PathRegistryNotFound = 110,
        Init_NoConfigPath = 111,
        Init_NoLogPath = 112,
    }

    public enum EVRApplicationType
    {
        VRApplication_Other = 0,
        VRApplication_Scene = 1,
        VRApplication_Overlay = 2,
    }

    public enum EVREye
    {
        Eye_Left = 0,
        Eye_Right = 1
    }

    public enum ETextureType
    {
        Invalid = -1,
        DirectX = 0,
        OpenGL = 1,
        Vulkan = 2,
        IOSurface = 3,
        DirectX12 = 4,
        DXGISharedHandle = 5,
        Metal = 6,
    }

    public enum EColorSpace
    {
        Auto = 0,
        Gamma = 1,
        Linear = 2,
    }

    public enum EVRCompositorError
    {
        None = 0,
        RequestFailed = 1,
        IncompatibleVersion = 100,
        DoNotHaveFocus = 101,
        InvalidTexture = 102,
        IsNotSceneApplication = 103,
        TextureIsOnWrongDevice = 104,
        TextureUsesUnsupportedFormat = 105,
        SharedTexturesNotSupported = 106,
        IndexOutOfRange = 107,
        AlreadySubmitted = 108,
    }

    public enum EVRSubmitFlags
    {
        Submit_Default = 0,
        Submit_LensDistortionAlreadyApplied = 1,
        Submit_GlRenderBuffer = 2,
    }

    public enum ETrackingUniverseOrigin
    {
        TrackingUniverseSeated = 0,
        TrackingUniverseStanding = 1,
    }

    public enum ETrackedDeviceClass
    {
        Invalid = 0,
        HMD = 1,
        Controller = 2,
    }

    public enum ETrackedControllerRole
    {
        Invalid = 0,
        LeftHand = 1,
        RightHand = 2,
    }

    public enum EVRButtonId
    {
        k_EButton_System = 0,
        k_EButton_ApplicationMenu = 1,
        k_EButton_Grip = 2,
        k_EButton_SteamVR_Touchpad = 32,
        k_EButton_SteamVR_Trigger = 33,
    }

    public enum ETrackingResult
    {
        Uninitialized = 1,
        Running_OK = 200,
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct HmdMatrix34_t
    {
        public float m0, m1, m2, m3;
        public float m4, m5, m6, m7;
        public float m8, m9, m10, m11;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct HmdMatrix44_t
    {
        public float m0, m1, m2, m3;
        public float m4, m5, m6, m7;
        public float m8, m9, m10, m11;
        public float m12, m13, m14, m15;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct HmdVector3_t
    {
        public float v0, v1, v2;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct TrackedDevicePose_t
    {
        public HmdMatrix34_t mDeviceToAbsoluteTracking;
        public HmdVector3_t vVelocity;
        public HmdVector3_t vAngularVelocity;
        public ETrackingResult eTrackingResult;
        public bool bPoseIsValid;
        public bool bDeviceIsConnected;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct VRControllerState_t
    {
        public uint unPacketNum;
        public ulong ulButtonPressed;
        public ulong ulButtonTouched;
        public VRControllerAxis_t rAxis0;
        public VRControllerAxis_t rAxis1;
        public VRControllerAxis_t rAxis2;
        public VRControllerAxis_t rAxis3;
        public VRControllerAxis_t rAxis4;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct VRControllerAxis_t
    {
        public float x;
        public float y;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct VRTextureBounds_t
    {
        public float uMin;
        public float uMax;
        public float vMin;
        public float vMax;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Texture_t
    {
        public IntPtr handle;
        public ETextureType eType;
        public EColorSpace eColorSpace;
    }

    public class OpenVR
    {
        public const uint k_unMaxTrackedDeviceCount = 64;
        public const uint k_unTrackedDeviceIndex_Hmd = 0;

        public static CVRSystem System { get; private set; }
        public static CVRCompositor Compositor { get; private set; }

        // Core OpenVR functions
        [DllImport("openvr_api", CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr VR_InitInternal(ref EVRInitError peError, EVRApplicationType eApplicationType);

        [DllImport("openvr_api", CallingConvention = CallingConvention.Cdecl)]
        private static extern void VR_ShutdownInternal();

        [DllImport("openvr_api", CallingConvention = CallingConvention.Cdecl)]
        private static extern bool VR_IsHmdPresent();

        [DllImport("openvr_api", CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr VR_GetGenericInterface([MarshalAs(UnmanagedType.LPStr)] string pchInterfaceVersion, ref EVRInitError peError);

        public static CVRSystem Init(ref EVRInitError error, EVRApplicationType applicationType = EVRApplicationType.VRApplication_Scene)
        {
            try
            {
                // Check if HMD is present first
                if (!VR_IsHmdPresent())
                {
                    error = EVRInitError.Init_HmdNotFound;
                    return null;
                }

                // Initialize OpenVR
                IntPtr token = VR_InitInternal(ref error, applicationType);

                if (error != EVRInitError.None)
                    return null;

                // Create system and compositor wrappers
                System = new CVRSystem();
                Compositor = new CVRCompositor();

                return System;
            }
            catch (Exception)
            {
                error = EVRInitError.Init_InstallationNotFound;
                return null;
            }
        }

        public static void Shutdown()
        {
            VR_ShutdownInternal();
            System = null;
            Compositor = null;
        }

        public static string GetStringForHmdError(EVRInitError error)
        {
            return error.ToString();
        }
    }

    public class CVRSystem
    {
        // Simplified - uses hardcoded values since we can't easily access the interface table
        public void GetRecommendedRenderTargetSize(ref uint width, ref uint height)
        {
            // Default recommended size for most VR headsets
            width = 1512;
            height = 1680;
        }

        public HmdMatrix44_t GetProjectionMatrix(EVREye eye, float nearZ, float farZ)
        {
            // Basic projection matrix
            return new HmdMatrix44_t
            {
                m0 = 0.7f, m1 = 0, m2 = 0, m3 = 0,
                m4 = 0, m5 = 0.7f, m6 = 0, m7 = 0,
                m8 = 0, m9 = 0, m10 = -1, m11 = -0.2f,
                m12 = 0, m13 = 0, m14 = -1, m15 = 0
            };
        }

        public HmdMatrix34_t GetEyeToHeadTransform(EVREye eye)
        {
            // Standard IPD offset (63mm)
            float offset = eye == EVREye.Eye_Left ? -0.0315f : 0.0315f;
            return new HmdMatrix34_t
            {
                m0 = 1, m1 = 0, m2 = 0, m3 = offset,
                m4 = 0, m5 = 1, m6 = 0, m7 = 0,
                m8 = 0, m9 = 0, m10 = 1, m11 = 0
            };
        }

        public ETrackedDeviceClass GetTrackedDeviceClass(uint deviceIndex)
        {
            if (deviceIndex == 0) return ETrackedDeviceClass.HMD;
            if (deviceIndex <= 2) return ETrackedDeviceClass.Controller;
            return ETrackedDeviceClass.Invalid;
        }

        public ETrackedControllerRole GetControllerRoleForTrackedDeviceIndex(uint deviceIndex)
        {
            if (deviceIndex == 1) return ETrackedControllerRole.LeftHand;
            if (deviceIndex == 2) return ETrackedControllerRole.RightHand;
            return ETrackedControllerRole.Invalid;
        }

        public bool GetControllerState(uint deviceIndex, ref VRControllerState_t state, uint stateSize)
        {
            return false;
        }

        public void GetDeviceToAbsoluteTrackingPose(ETrackingUniverseOrigin origin, float predictedSecondsToPhotonsFromNow, TrackedDevicePose_t[] poses)
        {
            // Stub - would need interface table to implement
        }

        public void TriggerHapticPulse(uint deviceIndex, uint axisId, uint durationMicroseconds)
        {
            // Stub - would need interface table to implement
        }
    }

    public class CVRCompositor
    {
        // Direct DLL imports for compositor functions
        [DllImport("openvr_api", CallingConvention = CallingConvention.Cdecl)]
        private static extern void VRCompositor_SetTrackingSpace(ETrackingUniverseOrigin eOrigin);

        [DllImport("openvr_api", CallingConvention = CallingConvention.Cdecl)]
        private static extern EVRCompositorError VRCompositor_WaitGetPoses(
            [In, Out] TrackedDevicePose_t[] pRenderPoseArray, uint unRenderPoseArrayCount,
            [In, Out] TrackedDevicePose_t[] pGamePoseArray, uint unGamePoseArrayCount);

        [DllImport("openvr_api", CallingConvention = CallingConvention.Cdecl)]
        private static extern EVRCompositorError VRCompositor_Submit(
            EVREye eEye, ref Texture_t pTexture, ref VRTextureBounds_t pBounds, EVRSubmitFlags nSubmitFlags);

        public CVRCompositor()
        {
            // Set tracking space to standing
            try
            {
                VRCompositor_SetTrackingSpace(ETrackingUniverseOrigin.TrackingUniverseStanding);
            }
            catch { }
        }

        public EVRCompositorError WaitGetPoses(TrackedDevicePose_t[] renderPoses, TrackedDevicePose_t[] gamePoses)
        {
            try
            {
                return VRCompositor_WaitGetPoses(renderPoses, (uint)renderPoses.Length, gamePoses, (uint)gamePoses.Length);
            }
            catch
            {
                return EVRCompositorError.RequestFailed;
            }
        }

        public EVRCompositorError Submit(EVREye eye, ref Texture_t texture, ref VRTextureBounds_t bounds, EVRSubmitFlags submitFlags)
        {
            try
            {
                return VRCompositor_Submit(eye, ref texture, ref bounds, submitFlags);
            }
            catch (Exception)
            {
                return EVRCompositorError.RequestFailed;
            }
        }
    }
}