using Aprillz.MewUI;
using Aprillz.MewUI.Controls;
using Aprillz.MewUI.Video.Sample.Diagnostics;
using MewUI.Extended;
using FFmpeg.AutoGen;
using Aprillz.MewUI.Video.Sample.Controls;

using DynamicBindings = FFmpeg.AutoGen.Bindings.DynamicallyLoaded.DynamicallyLoadedBindings;
namespace MewUIDemo;

static partial class DemoWindows
{
    public static Window CreateVideoPlayerWindow()
    {
        InitializeFFmpegBindings();

        var window = new VideoPlayerWindow();
 
        return window;
    }

    static void InitializeFFmpegBindings()
    {
        SampleLog.Write("InitializeFFmpegBindings begin.");
        string[] candidates = BuildFFmpegSearchPaths();

        // Pick the first candidate that actually contains FFmpeg shared libs - checking
        // Directory.Exists alone short-circuits on AppContext.BaseDirectory (always exists)
        // and prevents fall-through to Homebrew / system paths.
        string? libraryPath = candidates.FirstOrDefault(ContainsFFmpegLibs);
        if (!string.IsNullOrWhiteSpace(libraryPath))
        {
            SampleLog.Write($"FFmpeg library path selected: {libraryPath}");
            ffmpeg.RootPath = libraryPath;
            DynamicBindings.LibrariesPath = libraryPath;
        }
        else
        {
            SampleLog.Write($"No FFmpeg library directory contains avformat. Searched: [{string.Join(", ", candidates)}]. Falling back to default loader behavior.");
        }

        DynamicBindings.Initialize();
        SampleLog.Write("Dynamic FFmpeg bindings initialized.");
    }

    static bool ContainsFFmpegLibs(string directory)
    {
        if (!Directory.Exists(directory))
        {
            return false;
        }

        // Match the platform's library naming for libavformat (the most identifying FFmpeg
        // module). Versioned suffixes vary across distros and Homebrew formula bumps -
        // wildcard matching catches all of them.
        string[] patterns = OperatingSystem.IsWindows()
            ? ["avformat*.dll"]
            : OperatingSystem.IsMacOS()
                ? ["libavformat*.dylib"]
                : ["libavformat.so*"];

        foreach (var pattern in patterns)
        {
            try
            {
                if (Directory.EnumerateFiles(directory, pattern).Any())
                {
                    return true;
                }
            }
            catch
            {
                // Permission / IO error on a candidate - skip silently and try the next.
            }
        }

        return false;
    }

    static string[] BuildFFmpegSearchPaths()
    {
        // App-local locations (cross-platform): the user can drop the FFmpeg shared
        // libs next to the app and the loader picks them up before system paths.
        var paths = new List<string>
    {
        Path.Combine(AppContext.BaseDirectory, "ffmpeg-native"),
        AppContext.BaseDirectory,
    };

        if (OperatingSystem.IsWindows())
        {
            paths.Insert(0, Path.Combine(AppContext.BaseDirectory, "FFmpeg", "bin", "x64"));
            paths.Insert(1, Path.Combine(AppContext.BaseDirectory, "win-x64"));
            paths.Insert(2, Path.Combine(AppContext.BaseDirectory, "ffmpeg-native", "win-x64"));
        }
        else if (OperatingSystem.IsMacOS())
        {
            // Homebrew default install paths. Apple Silicon: /opt/homebrew, Intel: /usr/local.
            paths.Add("/opt/homebrew/lib");
            paths.Add("/usr/local/lib");
        }
        else if (OperatingSystem.IsLinux())
        {
            // FFMPEG_HOME / LD_LIBRARY_PATH overrides come first so a user-supplied
            // build (e.g. /opt/ffmpeg-8.0.1) wins over the distro-packaged libs.
            string? ffmpegHome = Environment.GetEnvironmentVariable("FFMPEG_HOME");
            if (!string.IsNullOrEmpty(ffmpegHome))
            {
                paths.Insert(0, Path.Combine(ffmpegHome, "lib"));
                paths.Insert(1, Path.Combine(ffmpegHome, "lib64"));
            }

            string? ldLibraryPath = Environment.GetEnvironmentVariable("LD_LIBRARY_PATH");
            if (!string.IsNullOrEmpty(ldLibraryPath))
            {
                foreach (var entry in ldLibraryPath.Split(':', StringSplitOptions.RemoveEmptyEntries))
                {
                    paths.Add(entry);
                }
            }

            // Common standalone-install prefixes (statically-linked FFmpeg drops, e.g.
            // /opt/ffmpeg-8.0.1, BtbN's master builds, custom /usr/local prefixes).
            // These come before the distro paths so newer custom builds shadow older
            // packaged ones - apt's libavcodec is often a major version behind.
            foreach (var prefix in new[] { "/opt/ffmpeg-8.0.1", "/opt/ffmpeg", "/usr/local" })
            {
                paths.Add(Path.Combine(prefix, "lib"));
                paths.Add(Path.Combine(prefix, "lib64"));
            }

            // Standard Linux package install paths (apt: libavcodec*, etc.).
            paths.Add("/usr/lib/x86_64-linux-gnu");
            paths.Add("/usr/lib/aarch64-linux-gnu");
            paths.Add("/usr/lib64");
            paths.Add("/usr/lib");
        }

        return [.. paths];
    }
}
