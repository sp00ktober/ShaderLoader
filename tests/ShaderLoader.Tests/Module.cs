using VerifyTests;
using System.Runtime.CompilerServices;

namespace ShaderLoader.Tests;

internal static class Module
{
    [ModuleInitializer]
    public static void Init() => VerifierSettings.UseUtf8NoBom();
}
