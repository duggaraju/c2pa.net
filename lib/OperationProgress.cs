// Copyright (c) All Contributors. All Rights Reserved. Licensed under the MIT License (MIT). See License.md in the repository root for more information.

namespace ContentAuthenticity;

/// <summary>
/// Progress reported by a reading, signing or ingredient operation.
/// </summary>
/// <param name="Phase">The phase the operation is in.</param>
/// <param name="Current">
/// A counter that starts at 1 and increases within <paramref name="Phase"/>. It restarts at 1 when a new phase
/// begins. Its unit depends on the phase, such as the chunk index while hashing.
/// </param>
/// <param name="Total">
/// The final value of <paramref name="Current"/> for this phase, or 0 when it isn't known in advance.
/// A value of 1 marks a phase that reports once.
/// </param>
public readonly record struct OperationProgress(C2paProgressPhase Phase, uint Current, uint Total)
{
    /// <summary>
    /// Gets whether the total for this phase is unknown. <see cref="Current"/> still increases,
    /// so it shows that the operation is running.
    /// </summary>
    public bool IsIndeterminate => Total == 0;

    /// <summary>
    /// Gets the completed fraction of this phase, from 0 to 1, or <see langword="null"/> when the total is unknown.
    /// </summary>
    public double? Fraction => Total == 0 ? null : Math.Min(1d, (double)Current / Total);
}