namespace WslManager.Wsl;

internal enum StartMode { Background, Terminal }
internal enum DistributionState { Unknown, Stopped, Running }
internal enum Operation { Start, Stop, Restart, Terminal, Folder, CopyIp, Installation }

internal sealed record Distribution(string Name, int? Version,
    DistributionState State, string? RegistrationId);
