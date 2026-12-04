using System;
using System.Collections.Concurrent;
using System.IO;
using Vortice.D3DCompiler;

namespace musicApp.Visualizer;

/// <summary>
/// Compiles entry points of the embedded shader files once per process (d3dcompiler_47 ships with Windows), so a
/// rebuilt GPU device after a driver reset reuses the bytecode. Visualizer.hlsl is the classic visualizer
/// (shader model 4.0), Fractal.hlsl the fractal one (5.0), Julia.hlsl the Julia zoom (4.0).
/// </summary>
internal static class ShaderLibrary
{
    public const string Classic = "Visualizer.hlsl";
    public const string Fractal = "Fractal.hlsl";
    public const string Julia = "Julia.hlsl";

    private static readonly ConcurrentDictionary<string, string> Sources = new();
    private static readonly ConcurrentDictionary<string, ReadOnlyMemory<byte>> Compiled = new();

    public static ReadOnlyMemory<byte> Vertex(string entryPoint) => Get(Classic, entryPoint, "vs_4_0");

    public static ReadOnlyMemory<byte> Pixel(string entryPoint) => Get(Classic, entryPoint, "ps_4_0");

    public static ReadOnlyMemory<byte> Get(string file, string entryPoint, string profile) =>
        Compiled.GetOrAdd($"{file}:{entryPoint}", _ => Compiler.Compile(Sources.GetOrAdd(file, Read), entryPoint, file,
            profile, ShaderFlags.OptimizationLevel3, EffectFlags.None));

    private static string Read(string file)
    {
        string name = $"musicApp.Visualizer.Shaders.{file}";
        using var stream = typeof(ShaderLibrary).Assembly.GetManifestResourceStream(name)
            ?? throw new InvalidOperationException($"Missing embedded shader {name}.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
