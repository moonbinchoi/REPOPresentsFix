// Stands in for BepInEx's HarmonyXInterop.dll, which only rewrites plugins built for Harmony 1. None here is.
using System;
using Mono.Cecil;
[assembly: System.Reflection.AssemblyVersion("1.0.0.0")]
namespace HarmonyXInterop
{
    public static class HarmonyInterop
    {
        public static void Initialize(string cachePath) { }
        public static byte[] TryShim(string path, string gameRootDirectory, Action<string> logMessage = null, ReaderParameters readerParameters = null) => null;
    }
}
