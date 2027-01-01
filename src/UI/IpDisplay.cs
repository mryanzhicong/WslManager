using System;
using System.ComponentModel;
using System.Diagnostics;

namespace WslManager.UI;

internal sealed class IpDisplay : INotifyPropertyChanged
{
    private long? sampledAt;
    private long? attemptedAt;
    private bool sampling;
    private int generation;
    public string Text { get; private set; } = "—";
    public bool HasIp => Text != "—";
    public event PropertyChangedEventHandler? PropertyChanged;

    internal int? BeginSample(bool force = false)
    {
        if (sampling) return null;
        if (!force && sampledAt.HasValue && Stopwatch.GetElapsedTime(sampledAt.Value) < TimeSpan.FromMinutes(1)) return null;
        if (!force && !sampledAt.HasValue && attemptedAt.HasValue && Stopwatch.GetElapsedTime(attemptedAt.Value) < TimeSpan.FromSeconds(5)) return null;
        sampling = true;
        attemptedAt = Stopwatch.GetTimestamp();
        return generation;
    }

    internal void Complete(int sampleGeneration, string? address)
    {
        if (sampleGeneration != generation) return;
        sampling = false;
        if (!string.IsNullOrWhiteSpace(address))
        {
            sampledAt = Stopwatch.GetTimestamp();
            SetText(address);
        }
        else if (!sampledAt.HasValue)
        {
            SetText("—");
        }
    }

    internal void Update(string address)
    {
        if (string.IsNullOrWhiteSpace(address)) return;
        generation++;
        sampling = false;
        sampledAt = Stopwatch.GetTimestamp();
        attemptedAt = sampledAt;
        SetText(address);
    }

    internal void Reset()
    {
        generation++;
        sampling = false;
        sampledAt = null;
        attemptedAt = null;
        SetText("—");
    }

    private void SetText(string value)
    {
        if (Text == value) return;
        Text = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Text)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HasIp)));
    }
}
