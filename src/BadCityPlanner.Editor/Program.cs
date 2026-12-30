using Avalonia;
using Avalonia.OpenGL;
using BadCityPlanner.Core.Storage;
using BadCityPlanner.Editor.Export;

namespace BadCityPlanner.Editor;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args) =>
        args is [var world, "--export", var target] ? Export(world, target) : BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);

    /// <summary>Exports without opening a window, for scripts and build pipelines.</summary>
    private static int Export(string worldFolder, string target)
    {
        try
        {
            var (world, warnings) = WorldStore.Load(worldFolder);
            foreach (var warning in warnings) Console.Error.WriteLine(warning);
            WorldExporter.Export(world, target);
            return 0;
        }
        catch (Exception e)
        {
            Console.Error.WriteLine(e.Message);
            return 1;
        }
    }

    public static AppBuilder BuildAvaloniaApp()
    {
        var builder = AppBuilder.Configure<App>().UsePlatformDetect().WithInterFont().LogToTrace();
        // Development only: run on Linux without a GPU, e.g. in a cloud session under Xvfb.
        // "es" uses the same OpenGL flavour as Windows, "gl" uses desktop OpenGL.
        if (Environment.GetEnvironmentVariable("BADCITY_SOFTWARE_GL") is { Length: > 0 } flavour)
            builder = builder.With(new X11PlatformOptions
            {
                RenderingMode = flavour == "es" ? [X11RenderingMode.Egl] : [X11RenderingMode.Glx],
                GlxRendererBlacklist = [],
                GlProfiles = [flavour == "es" ? new GlVersion(GlProfileType.OpenGLES, 3, 0) : new GlVersion(GlProfileType.OpenGL, 3, 3)]
            });
        return builder;
    }
}
