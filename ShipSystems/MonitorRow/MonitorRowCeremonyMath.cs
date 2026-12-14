using System;
using System.Collections.Generic;

namespace Y4NGZCompany.ShipSystems.MonitorRow
{
    /// <summary>
    /// One render step of the rewards typewriter. A step is what actually hits
    /// the rig camera: several characters appear together and one tick plays,
    /// which is what keeps the effect readable as typing while the render rate
    /// stays bounded no matter how fast the configured character delay is.
    /// </summary>
    internal readonly struct MonitorRowTypewriterStep
    {
        internal MonitorRowTypewriterStep(
            int lineIndex,
            int visibleChars,
            float delaySeconds,
            bool lineCompleted)
        {
            LineIndex = lineIndex;
            VisibleChars = visibleChars;
            DelaySeconds = delaySeconds;
            LineCompleted = lineCompleted;
        }

        internal int LineIndex { get; }

        /// <summary>Characters of the line visible once this step renders.</summary>
        internal int VisibleChars { get; }

        /// <summary>The wait after this step renders, before the next one.</summary>
        internal float DelaySeconds { get; }

        /// <summary>True on the step that finishes its line.</summary>
        internal bool LineCompleted { get; }
    }

    /// <summary>
    /// Pure, Unity-free arithmetic for the quota rewards ceremony: the typewriter schedule the
    /// big monitors follow.
    /// </summary>
    internal static class MonitorRowCeremonyMath
    {
        /// <summary>
        /// The floor between two rig renders. Each render is a manual HDRP
        /// camera pass costing multiple milliseconds, so the batching below is
        /// a hard bound rather than a preference: no configured character delay
        /// may produce more renders per second than this allows.
        /// </summary>
        internal const float MinRenderStepSeconds = 1f / 15f;

        /// <summary>
        /// A safety ceiling on total typing time. Content is never truncated to
        /// meet it; the character delay is compressed proportionally instead.
        /// </summary>
        internal const float MaxTypingSecondsDefault = 20f;

        /// <summary>
        /// The render steps that type <paramref name="lines"/> out one line at
        /// a time. Whitespace reveals free — it rides along with the batch it
        /// precedes and adds no delay, exactly as the takeover dialogue's
        /// typewriter treats it.
        /// </summary>
        internal static MonitorRowTypewriterStep[] BuildTypewriterSchedule(
            string[] lines,
            float secondsPerChar,
            float minRenderStepSeconds,
            float maxTypingSeconds)
        {
            if (lines == null || lines.Length == 0)
                return Array.Empty<MonitorRowTypewriterStep>();

            secondsPerChar = Clamp(secondsPerChar, 0.001f, 1f);
            minRenderStepSeconds = Clamp(minRenderStepSeconds, 0.01f, 1f);
            if (maxTypingSeconds <= 0f)
                maxTypingSeconds = MaxTypingSecondsDefault;

            // Compression, not truncation: when the ideal schedule would run
            // longer than the ceiling, every character gets proportionally
            // faster and every line still types in full.
            int totalTypedChars = 0;
            for (int i = 0; i < lines.Length; i++)
                totalTypedChars += CountTypedCharacters(lines[i]);
            float idealSeconds = totalTypedChars * secondsPerChar;
            float effectiveSecondsPerChar = idealSeconds > maxTypingSeconds
                ? secondsPerChar * (maxTypingSeconds / idealSeconds)
                : secondsPerChar;

            // Batching: enough characters per render step that the wait between
            // two renders never undercuts the floor.
            int charsPerStep = Math.Max(
                1,
                (int)Math.Ceiling(minRenderStepSeconds / effectiveSecondsPerChar));

            List<MonitorRowTypewriterStep> steps = new List<MonitorRowTypewriterStep>();
            for (int lineIndex = 0; lineIndex < lines.Length; lineIndex++)
            {
                string line = lines[lineIndex] ?? string.Empty;
                if (line.Length == 0)
                {
                    steps.Add(new MonitorRowTypewriterStep(lineIndex, 0, 0f, true));
                    continue;
                }

                int position = 0;
                while (position < line.Length)
                {
                    int typedInBatch = 0;
                    while (position < line.Length && typedInBatch < charsPerStep)
                    {
                        if (!char.IsWhiteSpace(line[position]))
                            typedInBatch++;
                        position++;
                    }
                    // Trailing whitespace costs nothing; sweep it into this step
                    // so no step exists only to reveal spaces.
                    while (position < line.Length && char.IsWhiteSpace(line[position]))
                        position++;

                    bool completed = position >= line.Length;
                    steps.Add(new MonitorRowTypewriterStep(
                        lineIndex,
                        position,
                        typedInBatch * effectiveSecondsPerChar,
                        completed));
                }
            }

            return steps.ToArray();
        }

        private static int CountTypedCharacters(string line)
        {
            if (string.IsNullOrEmpty(line))
                return 0;
            int count = 0;
            for (int i = 0; i < line.Length; i++)
            {
                if (!char.IsWhiteSpace(line[i]))
                    count++;
            }
            return count;
        }

        private static float Clamp(float value, float min, float max)
        {
            if (value < min) return min;
            if (value > max) return max;
            return value;
        }
    }
}
