namespace App.Core.Lemonade;

/// <summary>
/// One completed Make it 3D dialog run: the model bytes plus the provenance shown in the
/// chat trace (model, source image, options, duration, where it was saved).
/// </summary>
public sealed record Lemonade3DRunInfo(
    Lemonade3DResult Result,
    string FileName,
    string Trace,
    TimeSpan Elapsed,
    Lemonade3DCreationResult? Saved = null);
