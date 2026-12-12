using System;
using System.Collections.Generic;

namespace Engine.Core.Serialization
{
    /// <summary>
    /// Describes what a lenient load recovered (warnings / substituted defaults)
    /// and keeps the ORIGINAL raw bytes of the source as they were read at load
    /// time — before any parse-repair. Pure engine-side data: the editor retains
    /// reports and decides how to back the file up / surface the recovery; the
    /// engine never touches editor or host code.
    /// </summary>
    public sealed class LoadRecoveryReport
    {
        /// <summary>File the recovery came from (or a pseudo source like "&lt;in-memory&gt;").</summary>
        public string SourcePath { get; }

        /// <summary>
        /// Raw bytes of the source as read at load time. Null only for sources
        /// that are not files (in-memory YAML round-trips).
        /// </summary>
        public byte[]? OriginalBytes { get; }

        /// <summary>
        /// The recovery notes, verbatim the same strings the lenient loaders log
        /// through <see cref="Engine.Core.Utilities.Log"/>.
        /// </summary>
        public IReadOnlyList<string> Notes { get; }

        public LoadRecoveryReport(string sourcePath, byte[]? originalBytes, IReadOnlyList<string> notes)
        {
            SourcePath = sourcePath ?? throw new ArgumentNullException(nameof(sourcePath));
            OriginalBytes = originalBytes;
            Notes = notes ?? Array.Empty<string>();
        }
    }
}
