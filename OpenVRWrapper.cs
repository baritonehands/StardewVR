using System;
using System.Runtime.InteropServices;

namespace Valve.VR
{
    // Minimal OpenVR wrapper for Stardew Valley VR mod
    // This provides basic VR functionality without requiring the full OpenVR SDK
    
    public enum EVRInitError
    {
        None = 0,
        Unknown = 1,
        Init_InstallationNotFound = 100,
        Init_HmdNotFound = 108,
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
        DirectX = 0,
        OpenGL = 1,
        Vulkan = 2,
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
    }

    public enum EVRSubmitFlags
    {
        Submit_Default = 0,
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

    public enum ETrackingUniverseOrigin
    {
        TrackingUniverseSeated = 0,
        TrackingUniverseStanding = 1,
    }

    public enum EVRButtonId
    {
        k_EButton_System = 0,
        k_EButton_ApplicationMenu = 1,
        k_EButton_Grip = 2,
        k_EButton_DPad_Left = 3,
        k_EButton_DPad_Up = 4,
        k_EButton_DPad_Right = 5,
        k_EButton_DPad_Down = 6,
        k_EButton_A = 7,
        k_EButton_SteamVR_Touchpad = 32,
        k_EButton_SteamVR_Trigger = 33,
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
    public struct HmdVector3_t
    {
        public float v0, v1, v2;
    }

    public enum ETrackingResult
    {
        Uninitialized = 1,
        Running_OK = 200,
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

    public class OpenVR
    {
        public const uint k_unMaxTrackedDeviceCount = 64;
        public const uint k_unTrackedDeviceIndex_Hmd = 0;

        private static CVRSystem _system;
        private static CVRCompositor _compositor;

        public static CVRSystem System => _system;
        public static CVRCompositor Compositor => _compositor;

        public static CVRSystem Init(ref EVRInitError error, EVRApplicationType applicationType = EVRApplicationType.VRApplication_Scene)
        {
            try
            {
                IntPtr token = VR_InitInternal(ref error, applicationType);
                if (error != EVRInitError.None)
                    return null;

                _system = new CVRSystem();
                _compositor = new CVRCompositor();
                return _system;
            }
            catch (DllNotFoundException)
            {
                error = EVRInitError.Init_InstallationNotFound;
                return null;
            }
        }

        public static void Shutdown()
        {
            VR_ShutdownInternal();
            _system = null;
            _compositor = null;
        }

        public static string GetStringForHmdError(EVRInitError error)
        {
            return error.ToString();
        }

        [DllImport("openvr_api", EntryPoint = "VR_InitInternal", CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr VR_InitInternal(ref EVRInitError peError, EVRApplicationType eApplicationType);

        [DllImport("openvr_api", EntryPoint = "VR_ShutdownInternal", CallingConvention = CallingConvention.Cdecl)]
        private static extern void VR_ShutdownInternal();
    }

    public class CVRSystem
    {
        public void GetRecommendedRenderTargetSize(ref uint width, ref uint height)
        {
            width = 1512;  // Default for most headsets
            height = 1680;
        }

        public HmdMatrix44_t GetProjectionMatrix(EVREye eye, float nearZ, float farZ)
        {
            // Return a basic projection matrix
            return new HmdMatrix44_t();
        }

        public HmdMatrix34_t GetEyeToHeadTransform(EVREye eye)
        {
            // Return identity with small stereo offset
            float offset = eye == EVREye.Eye_Left ? -0.032f : 0.032f;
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
            if (deviceIndex == 1 || deviceIndex == 2) return ETrackedDeviceClass.Controller;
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
            return false; // Simplified - real implementation would call native function
        }

        public void GetDeviceToAbsoluteTrackingPose(ETrackingUniverseOrigin origin, float predictedSecondsToPhotonsFromNow, TrackedDevicePose_t[] poses)
        {
            // Simplified - would get actual poses from VR system
        }

        public void TriggerHapticPulse(uint deviceIndex, uint axisId, uint durationMicroseconds)
        {
            // Simplified - would trigger actual haptic feedback
        }
    }

    public class CVRCompositor
    {
        public EVRCompositorError WaitGetPoses(TrackedDevicePose_t[] renderPoses, TrackedDevicePose_t[] gamePoses)
        {
            return EVRCompositorError.None;
        }

        public EVRCompositorError Submit(EVREye eye, ref Texture_t texture, ref VRTextureBounds_t bounds, EVRSubmitFlags submitFlags)
        {
            return EVRCompositorError.None;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Texture_t
    {
        public IntPtr handle;
        public ETextureType eType;
        public EColorSpace eColorSpace;
    }
}
