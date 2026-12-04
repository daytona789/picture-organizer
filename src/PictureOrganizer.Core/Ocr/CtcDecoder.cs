namespace PictureOrganizer.Core.Ocr;

/// <summary>
/// Connectionist Temporal Classification (CTC) greedy decoder for OCR sequence models.
/// Converts sequence prediction probability distributions into text strings with confidence scores.
/// </summary>
public static class CtcDecoder
{
    /// <summary>
    /// Decodes a 2D matrix of shape [timeSteps, vocabSize] using greedy CTC decoding.
    /// </summary>
    /// <param name="probabilities">Flattened row-major probability/logit matrix.</param>
    /// <param name="timeSteps">Number of time sequence steps (rows).</param>
    /// <param name="vocabSize">Size of vocabulary including blank token (columns).</param>
    /// <param name="vocabulary">List of character strings corresponding to token IDs 1..N (0 is blank).</param>
    /// <param name="blankIndex">Index of the CTC blank token (default 0).</param>
    public static (string Text, float Confidence) Decode(
        ReadOnlySpan<float> probabilities,
        int timeSteps,
        int vocabSize,
        IReadOnlyList<string> vocabulary,
        int blankIndex = 0)
    {
        ArgumentNullException.ThrowIfNull(vocabulary);
        if (timeSteps <= 0 || vocabSize <= 0)
        {
            return (string.Empty, 0f);
        }

        if (probabilities.Length < timeSteps * vocabSize)
        {
            throw new ArgumentException("Probability buffer is smaller than timeSteps * vocabSize.", nameof(probabilities));
        }

        var chars = new List<string>();
        var confidences = new List<float>();

        var lastIndex = -1;

        for (var t = 0; t < timeSteps; t++)
        {
            var rowOffset = t * vocabSize;
            var maxIndex = 0;
            var maxVal = probabilities[rowOffset];

            for (var v = 1; v < vocabSize; v++)
            {
                var val = probabilities[rowOffset + v];
                if (val > maxVal)
                {
                    maxVal = val;
                    maxIndex = v;
                }
            }

            if (maxIndex != blankIndex && maxIndex != lastIndex)
            {
                var vocabIndex = blankIndex == 0 ? maxIndex - 1 : maxIndex;
                if (vocabIndex >= 0 && vocabIndex < vocabulary.Count)
                {
                    chars.Add(vocabulary[vocabIndex]);
                    confidences.Add(maxVal);
                }
            }

            lastIndex = maxIndex;
        }

        if (chars.Count == 0)
        {
            return (string.Empty, 0f);
        }

        var text = string.Concat(chars);
        var avgConf = confidences.Sum() / confidences.Count;
        return (text, avgConf);
    }
}
