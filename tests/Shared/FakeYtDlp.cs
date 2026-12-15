namespace YtMp3.Tests.Shared;

/// <summary>
/// A shell script that behaves like yt-dlp for the options YtDlpExtractor uses: prints canned
/// metadata, "downloads" a generated audio file with progress lines, or fails like YouTube's bot check.
/// Records the arguments and the cookies it was given. Unix only.
/// </summary>
public sealed class FakeYtDlp : IDisposable
{
    private readonly TempDir _dir = new();

    public string Path => System.IO.Path.Combine(_dir.Path, "yt-dlp");
    public string ArgsLog => System.IO.Path.Combine(_dir.Path, "args.log");
    public string CookiesSeen => System.IO.Path.Combine(_dir.Path, "cookies.seen");

    public static bool Supported => !OperatingSystem.IsWindows();

    public static async Task<FakeYtDlp> CreateAsync(string metadataJson, string mode = "ok")
    {
        var fake = new FakeYtDlp();
        var dir = fake._dir.Path;
        await File.WriteAllTextAsync(System.IO.Path.Combine(dir, "meta.json"), metadataJson);
        await File.WriteAllTextAsync(System.IO.Path.Combine(dir, "mode"), mode);
        await TestMedia.CreateToneAsync(System.IO.Path.Combine(dir, "source.webm"), "libopus", 3);
        await File.WriteAllTextAsync(fake.Path, Script.Replace("\r\n", "\n"));
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(fake.Path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return fake;
    }

    public string Mode
    {
        set => File.WriteAllText(System.IO.Path.Combine(_dir.Path, "mode"), value);
    }

    public void Dispose() => _dir.Dispose();

    private const string Script = """
        #!/bin/sh
        here=$(dirname "$0")
        printf '%s\n' "$*" >> "$here/args.log"
        case " $* " in *" --version "*) echo 2026.12.12; exit 0;; esac
        mode=$(cat "$here/mode")
        if [ "$mode" = bot ]; then
          echo "WARNING: something harmless" >&2
          echo "ERROR: [youtube] abc: Sign in to confirm you’re not a bot. Use --cookies-from-browser or --cookies" >&2
          exit 1
        fi
        if [ "$mode" = slow ]; then sleep 30; fi
        prev=""; out=""
        for a in "$@"; do
          if [ "$prev" = "--cookies" ]; then cat "$a" > "$here/cookies.seen"; echo "rewritten" >> "$a"; fi
          if [ "$prev" = "--output" ]; then out="$a"; fi
          prev="$a"
        done
        case " $* " in *" --dump-single-json "*) cat "$here/meta.json"; exit 0;; esac
        file=$(printf '%s' "$out" | sed 's/%(ext)s/webm/')
        cp "$here/source.webm" "$file"
        echo "[download] Destination: $file"
        echo "[ytmp3-progress]25/100/NA"
        echo "[ytmp3-progress]50/NA/100"
        echo "[ytmp3-progress]100/100/NA"
        echo "[ytmp3-file]$file|opus|webm|129.5"
        """;
}
