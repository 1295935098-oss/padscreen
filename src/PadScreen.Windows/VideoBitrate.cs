namespace PadScreen;

internal sealed record VideoFeedback(int Samples, double AckP95, int Skipped, long At);

// Adjust the live AMF target only. Do not mutate the user's quality,
// resolution, encoder config, JPEG settings or refresh rate.
internal struct VideoBitrate
{
    private int _level, _stress, _healthy;

    internal int Adjust(bool enabled, int ceiling, int floor, int fps, int fullFrames, long now,
        VideoFeedback feedback)
    {
        if (!enabled || ceiling <= floor)
        {
            this = default;
            return ceiling;
        }
        int minimum = Math.Max(6, fps / 3);
        if (feedback != null && feedback.Samples >= minimum &&
            now - feedback.At is >= 0 and < 2500)
        {
            double fraction = feedback.AckP95 * fps / 1000.0;
            // Local display misses alone say nothing about bandwidth.
            // A stream of small patches can recover a previously reduced
            // rate, but patch traffic alone must never trigger a reduction.
            bool stress = fullFrames >= minimum &&
                (fraction >= 0.65 || (fraction >= 0.38 && feedback.Skipped >= 3));
            if (stress)
            {
                _healthy = 0;
                if (++_stress >= 2)
                {
                    _level = Math.Min(3, _level + 1);
                    _stress = 0;
                }
            }
            else
            {
                _stress = 0;
                if (fraction <= 0.36 && feedback.Skipped <= 2)
                {
                    if (++_healthy >= 5)
                    {
                        _level = Math.Max(0, _level - 1);
                        _healthy = 0;
                    }
                }
                else _healthy = 0;
            }
        }
        else _healthy = _stress = 0;
        return ceiling - (ceiling - floor) * _level / 3;
    }
}
