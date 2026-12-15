using YtMp3.Core;

namespace YtMp3.Cli;

/// <summary>Single-line progress bar that redraws in place (only when the console is interactive).</summary>
internal sealed class ConsoleProgress(string prefix) : IProgress<ConversionProgress>
{
    private const int BarWidth = 30;
    private int _lastPercent = -1;
    private ConversionStage _lastStage = (ConversionStage)(-1);
    private bool _drawn;

    public void Report(ConversionProgress value)
    {
        var percent = (int)(value.Overall * 100);
        if (percent == _lastPercent && value.Stage == _lastStage)
            return;
        _lastPercent = percent;
        _lastStage = value.Stage;

        if (Console.IsOutputRedirected)
            return;

        var filled = (int)(value.Overall * BarWidth);
        var bar = new string('#', filled) + new string('-', BarWidth - filled);
        Console.Write($"\r{prefix}[{bar}] {percent,3}% {value.Stage,-11}");
        _drawn = true;
    }

    public void Finish()
    {
        if (_drawn)
            Console.Write("\r" + new string(' ', prefix.Length + BarWidth + 20) + "\r");
        _drawn = false;
    }
}
