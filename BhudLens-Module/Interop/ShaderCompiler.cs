using System;
using System.Runtime.InteropServices;
using System.Text;
using SharpDX.Direct3D;

namespace BhudLens.Interop {
    internal static class ShaderCompiler {

        private const uint D3DCOMPILE_OPTIMIZATION_LEVEL3 = 1 << 15;

        [DllImport("d3dcompiler_47.dll", CharSet = CharSet.Ansi, CallingConvention = CallingConvention.StdCall)]
        private static extern int D3DCompile(byte[]  srcData,
                                             IntPtr  srcDataSize,
                                             string  sourceName,
                                             IntPtr  defines,
                                             IntPtr  include,
                                             string  entryPoint,
                                             string  target,
                                             uint    flags1,
                                             uint    flags2,
                                             out IntPtr code,
                                             out IntPtr errorMessages);

        public static byte[] Compile(string source, string entryPoint, string target) {
            byte[] sourceBytes = Encoding.UTF8.GetBytes(source);

            int result = D3DCompile(sourceBytes, (IntPtr)sourceBytes.Length, entryPoint, IntPtr.Zero, IntPtr.Zero, entryPoint, target, D3DCOMPILE_OPTIMIZATION_LEVEL3, 0, out var code, out var errors);

            using (var errorBlob = errors != IntPtr.Zero ? new Blob(errors) : null)
            using (var codeBlob = code != IntPtr.Zero ? new Blob(code) : null) {
                if (result < 0 || codeBlob == null) {
                    string message = errorBlob != null
                        ? Marshal.PtrToStringAnsi(errorBlob.BufferPointer, (int)errorBlob.BufferSize)
                        : $"0x{result:X8}";

                    throw new InvalidOperationException($"Failed to compile {entryPoint}: {message}");
                }

                var bytecode = new byte[(int)codeBlob.BufferSize];
                Marshal.Copy(codeBlob.BufferPointer, bytecode, 0, bytecode.Length);
                return bytecode;
            }
        }

    }
}
