using Avalonia;
using Avalonia.OpenGL;

namespace BadCityPlanner.Editor;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args) => BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);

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
