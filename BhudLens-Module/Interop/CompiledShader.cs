using System;
using System.IO;
using System.Threading.Tasks;

namespace BhudLens.Interop {

    // One entry point of an embedded shader, compiled on a worker thread so the frame never waits on the compiler.
    internal sealed class CompiledShader {

        private readonly string _resource;
        private readonly string _entryPoint;
        private readonly string _target;
        private readonly object _sync = new object();

        private Task<byte[]> _compile;

        public CompiledShader(string resource, string entryPoint, string target) {
            _resource   = resource;
            _entryPoint = entryPoint;
            _target     = target;
        }

        public void Start() {
            lock (_sync) {
                if (_compile == null) {
                    _compile = Task.Run(() => ShaderCompiler.Compile(ReadSource(_resource), _entryPoint, _target));
                }
            }
        }

        // Null until the bytecode is ready; rethrows the compiler's error if it failed.
        public byte[] TryGetBytecode() {
            Start();

            return _compile.IsCompleted ? _compile.GetAwaiter().GetResult() : null;
        }

        private static string ReadSource(string resource) {
            using (var stream = typeof(CompiledShader).Assembly.GetManifestResourceStream(resource))
            using (var reader = new StreamReader(stream ?? throw new InvalidOperationException($"Missing shader resource {resource}."))) {
                return reader.ReadToEnd();
            }
        }

    }
}
