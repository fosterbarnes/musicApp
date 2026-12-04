using System;
using System.Collections.Concurrent;
using System.IO;
using Vortice.D3DCompiler;

namespace musicApp.Visualizer;

/// <summary>
/// Compiles entry points of the embedded Visualizer.hlsl once per process (d3dcompiler_47 ships with Windows), so a
/// rebuilt GPU device after a driver reset reuses the bytecode.
/// </summary>
internal static class ShaderLibrary
{
    private const string ResourceName = "musicApp.Visualizer.Shaders.Visualizer.hlsl";

    private static readonly Lazy<string> Source = new(() =>
    {
        using var stream = typeof(ShaderLibrary).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException($"Missing embedded shader {ResourceName}.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    });

    private static readonly ConcurrentDictionary<string, ReadOnlyMemory<byte>> Compiled = new();

    public static ReadOnlyMemory<byte> Vertex(string entryPoint) => Get(entryPoint, "vs_4_0");

    public static ReadOnlyMemory<byte> Pixel(string entryPoint) => Get(entryPoint, "ps_4_0");

    private static ReadOnlyMemory<byte> Get(string entryPoint, string profile) =>
        Compiled.GetOrAdd(entryPoint, _ => Compiler.Compile(Source.Value, entryPoint, "Visualizer.hlsl", profile,
            ShaderFlags.OptimizationLevel3, EffectFlags.None));
}
