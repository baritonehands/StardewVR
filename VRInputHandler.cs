using System;
using Microsoft.Xna.Framework;
using StardewModdingAPI;
using Valve.VR;

namespace StardewVR
{
    public class VRInputHandler
    {
        private readonly IMonitor monitor;
        private CVRSystem vrSystem;
        
        // Controller indices
        private int leftControllerIndex = -1;
        private int rightControllerIndex = -1;
        
        // Controller states
        private VRControllerState_t leftControllerState;
        private VRControllerState_t rightControllerState;
        
        // Pose data
        private TrackedDevicePose_t[] controllerPoses = new TrackedDevicePose_t[OpenVR.k_unMaxTrackedDeviceCount];

        public Vector3 LeftControllerPosition { get; private set; }
        public Vector3 RightControllerPosition { get; private set; }
        public Quaternion LeftControllerRotation { get; private set; }
        public Quaternion RightControllerRotation { get; private set; }

        public VRInputHandler(IMonitor monitor)
        {
            this.monitor = monitor;
            InitializeControllers();
        }

        private void InitializeControllers()
        {
            this.vrSystem = OpenVR.System;
            
            if (this.vrSystem == null)
            {
                this.monitor.Log("VR System not initialized, cannot setup controllers", LogLevel.Warn);
                return;
            }

            // Find controller indices
            for (uint i = 0; i < OpenVR.k_unMaxTrackedDeviceCount; i++)
            {
                ETrackedDeviceClass deviceClass = this.vrSystem.GetTrackedDeviceClass(i);
                
                if (deviceClass == ETrackedDeviceClass.Controller)
                {
                    ETrackedControllerRole role = this.vrSystem.GetControllerRoleForTrackedDeviceIndex(i);
                    
                    if (role == ETrackedControllerRole.LeftHand)
                    {
                        this.leftControllerIndex = (int)i;
                        this.monitor.Log($"Left controller found at index {i}", LogLevel.Debug);
                    }
                    else if (role == ETrackedControllerRole.RightHand)
                    {
                        this.rightControllerIndex = (int)i;
                        this.monitor.Log($"Right controller found at index {i}", LogLevel.Debug);
                    }
                }
            }
        }

        public void Update()
        {
            if (this.vrSystem == null)
                return;

            // Update controller poses
            OpenVR.System.GetDeviceToAbsoluteTrackingPose(
                ETrackingUniverseOrigin.TrackingUniverseStanding,
                0,
                controllerPoses
            );

            // Update left controller
            if (this.leftControllerIndex >= 0)
            {
                UpdateController(
                    this.leftControllerIndex,
                    ref this.leftControllerState,
                    out Vector3 leftPos,
                    out Quaternion leftRot
                );
                this.LeftControllerPosition = leftPos;
                this.LeftControllerRotation = leftRot;
            }

            // Update right controller
            if (this.rightControllerIndex >= 0)
            {
                UpdateController(
                    this.rightControllerIndex,
                    ref this.rightControllerState,
                    out Vector3 rightPos,
                    out Quaternion rightRot
                );
                this.RightControllerPosition = rightPos;
                this.RightControllerRotation = rightRot;
            }
        }

        private void UpdateController(int index, ref VRControllerState_t state, out Vector3 position, out Quaternion rotation)
        {
            // Get controller state
            uint stateSize = (uint)System.Runtime.InteropServices.Marshal.SizeOf(typeof(VRControllerState_t));
            this.vrSystem.GetControllerState((uint)index, ref state, stateSize);

            // Get controller pose
            if (controllerPoses[index].bPoseIsValid)
            {
                Matrix controllerMatrix = ConvertMatrix(controllerPoses[index].mDeviceToAbsoluteTracking);
                position = controllerMatrix.Translation;
                rotation = Quaternion.CreateFromRotationMatrix(controllerMatrix);
            }
            else
            {
                position = Vector3.Zero;
                rotation = Quaternion.Identity;
            }
        }

        public bool IsButtonPressed(VRController controller, EVRButtonId button)
        {
            VRControllerState_t state = controller == VRController.Left ? this.leftControllerState : this.rightControllerState;
            ulong buttonMask = 1ul << (int)button;
            return (state.ulButtonPressed & buttonMask) != 0;
        }

        public bool IsButtonTouched(VRController controller, EVRButtonId button)
        {
            VRControllerState_t state = controller == VRController.Left ? this.leftControllerState : this.rightControllerState;
            ulong buttonMask = 1ul << (int)button;
            return (state.ulButtonTouched & buttonMask) != 0;
        }

        public Vector2 GetTouchpadAxis(VRController controller)
        {
            VRControllerState_t state = controller == VRController.Left ? this.leftControllerState : this.rightControllerState;
            return new Vector2(state.rAxis0.x, state.rAxis0.y);
        }

        public float GetTriggerAxis(VRController controller)
        {
            VRControllerState_t state = controller == VRController.Left ? this.leftControllerState : this.rightControllerState;
            return state.rAxis1.x;
        }

        public void TriggerHapticPulse(VRController controller, uint durationMicroseconds = 3999)
        {
            if (this.vrSystem == null)
                return;

            int index = controller == VRController.Left ? this.leftControllerIndex : this.rightControllerIndex;
            
            if (index >= 0)
            {
                this.vrSystem.TriggerHapticPulse((uint)index, 0u, durationMicroseconds);
            }
        }

        private Matrix ConvertMatrix(HmdMatrix34_t pose)
        {
            return new Matrix(
                pose.m0, pose.m1, pose.m2, pose.m3,
                pose.m4, pose.m5, pose.m6, pose.m7,
                pose.m8, pose.m9, pose.m10, pose.m11,
                0.0f, 0.0f, 0.0f, 1.0f
            );
        }
    }

    public enum VRController
    {
        Left,
        Right
    }
}
