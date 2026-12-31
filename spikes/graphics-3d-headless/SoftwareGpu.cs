using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Headless3D;

// Dawn opens "libvulkan.so.1" by name. On a machine without one, this restarts the process with that name
// pointing at SwiftShader, a Vulkan driver that runs on the CPU and comes from a NuGet package.
public static class SoftwareGpu
{
    private const string Marker = "HEADLESS3D_SOFTWARE";

    public static int? Restart(string[] args)
    {
        if (!OperatingSystem.IsLinux() || Environment.GetEnvironmentVariable(Marker) is not null and not "force") return null;
        if (Environment.GetEnvironmentVariable(Marker) != "force" && NativeLibrary.TryLoad("libvulkan.so.1", out _)) return null;
        string id = RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "linux-arm64" : "linux-x64";
        string[] places = [Path.Combine(AppContext.BaseDirectory, "libvk_swiftshader.so"), Path.Combine(AppContext.BaseDirectory, "runtimes", id, "native", "libvk_swiftshader.so")];
        string driver = places.FirstOrDefault(File.Exists) ?? throw new FileNotFoundException("The software graphics driver is missing.");
        string folder = Directory.CreateTempSubdirectory("headless3d").FullName;
        try
        {
            File.CreateSymbolicLink(Path.Combine(folder, "libvulkan.so.1"), driver);
            var start = new ProcessStartInfo(Environment.ProcessPath!, Path.GetFileNameWithoutExtension(Environment.ProcessPath) == "dotnet" ? [typeof(SoftwareGpu).Assembly.Location, .. args] : args);
            start.Environment["LD_LIBRARY_PATH"] = folder + ":" + Environment.GetEnvironmentVariable("LD_LIBRARY_PATH");
            start.Environment[Marker] = "1";
            using var child = Process.Start(start)!;
            child.WaitForExit();
            return child.ExitCode;
        }
        finally { Directory.Delete(folder, true); }
    }
}
