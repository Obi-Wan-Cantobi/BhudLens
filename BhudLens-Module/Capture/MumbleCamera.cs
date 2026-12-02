using System;
using Blish_HUD;
using BhudLens.Ipc;
using Microsoft.Xna.Framework;

namespace BhudLens.Capture {

    // A camera in MumbleLink space (left-handed, y up), the space gw2-good-render reports the game's camera in.
    internal readonly struct MumbleCamera {

        public readonly Vector3 Position;
        public readonly Vector3 Front;
        public readonly Vector3 Up;
        public readonly float   FieldOfView;
        public readonly float   AspectRatio;

        public Vector3 Right => Vector3.Cross(this.Up, this.Front);

        public float TanHalfHeight => (float)Math.Tan(this.FieldOfView * 0.5f);
        public float TanHalfWidth  => this.TanHalfHeight * this.AspectRatio;

        public MumbleCamera(Vector3 position, Vector3 front, Vector3 up, float fieldOfView, float aspectRatio) {
            this.Position    = position;
            this.Front       = front;
            this.Up          = up;
            this.FieldOfView = fieldOfView;
            this.AspectRatio = aspectRatio;
        }

        // Matches PlayerCamera, which swaps MumbleLink's y and z and derives up from the world's up axis.
        public static MumbleCamera FromBlish() {
            var camera  = GameService.Gw2Mumble.PlayerCamera;
            var forward  = camera.Forward;
            var position = camera.Position;
            var front    = Vector3.Normalize(new Vector3(forward.X, forward.Z, forward.Y));
            var up      = Vector3.UnitY - front * Vector3.Dot(front, Vector3.UnitY);

            up = up.LengthSquared() > 1e-6f ? Vector3.Normalize(up) : Vector3.UnitZ;

            return new MumbleCamera(new Vector3(position.X, position.Z, position.Y), front, up, camera.FieldOfView, GameService.Graphics.AspectRatio);
        }

        // The up vector given is the one handed to lookAt, which need not be perpendicular to front.
        public static unsafe MumbleCamera Read(float* fields) {
            var camera = new MumbleCamera(new Vector3(fields[IpcConstants.CAMERA_POSITION], fields[IpcConstants.CAMERA_POSITION + 1], fields[IpcConstants.CAMERA_POSITION + 2]),
                                    new Vector3(fields[IpcConstants.CAMERA_FRONT], fields[IpcConstants.CAMERA_FRONT + 1], fields[IpcConstants.CAMERA_FRONT + 2]),
                                    new Vector3(fields[IpcConstants.CAMERA_UP],    fields[IpcConstants.CAMERA_UP    + 1], fields[IpcConstants.CAMERA_UP    + 2]),
                                    fields[IpcConstants.CAMERA_FOV],
                                    fields[IpcConstants.CAMERA_ASPECT]);

            var front = Vector3.Normalize(camera.Front);
            var right = Vector3.Cross(camera.Up, front);

            if (right.LengthSquared() <= 1e-12f) return camera;

            right = Vector3.Normalize(right);

            return new MumbleCamera(camera.Position, front, Vector3.Cross(front, right), camera.FieldOfView, camera.AspectRatio);
        }

        public unsafe void Write(float* fields) {
            fields[IpcConstants.CAMERA_FRONT]     = this.Front.X;
            fields[IpcConstants.CAMERA_FRONT + 1] = this.Front.Y;
            fields[IpcConstants.CAMERA_FRONT + 2] = this.Front.Z;
            fields[IpcConstants.CAMERA_UP]        = this.Up.X;
            fields[IpcConstants.CAMERA_UP    + 1] = this.Up.Y;
            fields[IpcConstants.CAMERA_UP    + 2] = this.Up.Z;
            fields[IpcConstants.CAMERA_FOV]       = this.FieldOfView;
            fields[IpcConstants.CAMERA_ASPECT]    = this.AspectRatio;
            fields[IpcConstants.CAMERA_POSITION]     = this.Position.X;
            fields[IpcConstants.CAMERA_POSITION + 1] = this.Position.Y;
            fields[IpcConstants.CAMERA_POSITION + 2] = this.Position.Z;
        }

    }
}
