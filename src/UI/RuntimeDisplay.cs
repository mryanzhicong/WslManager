using System;
using System.ComponentModel;
using System.Diagnostics;

namespace WslManager.UI;

internal sealed class RuntimeDisplay : INotifyPropertyChanged
{
    private long? sampledAt;
    private double elapsedAtSample;
    private long? attemptedAt;
    private bool sampling;
    private int generation;
    public string Text { get; private set; } = "—";
    public event PropertyChangedEventHandler? PropertyChanged;

    internal static string Format(double seconds)
    {
        var span = TimeSpan.FromSeconds(Math.Max(0, Math.Floor(seconds)));
        string time = $"{span.Hours:00}:{span.Minutes:00}:{span.Seconds:00}";
        return span.Days == 0 ? time : $"{span.Days}天 {time}";
    }

    internal int? BeginSample(bool force = false)
    {
        if (sampling || (!force && attemptedAt.HasValue && Stopwatch.GetElapsedTime(attemptedAt.Value) < TimeSpan.FromMinutes(1))) return null;
        attemptedAt = Stopwatch.GetTimestamp();
        sampling = true;
        return generation;
    }

    internal void Complete(int sampleGeneration, double? seconds)
    {
        if (sampleGeneration != generation) return;
        sampling = false;
        if (seconds is double elapsed)
        {
            elapsedAtSample = elapsed;
            sampledAt = Stopwatch.GetTimestamp();
            Tick();
        }
    }

    internal void Reset()
    {
        generation++;
        sampling = false;
        attemptedAt = null;
        sampledAt = null;
        SetText("—");
    }

    internal void Tick()
    {
        if (sampledAt.HasValue) SetText(Format(elapsedAtSample + Stopwatch.GetElapsedTime(sampledAt.Value).TotalSeconds));
    }

    private void SetText(string text)
    {
        if (Text == text) return;
        Text = text;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Text)));
    }
}
