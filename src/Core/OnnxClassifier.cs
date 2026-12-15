using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace ApapNext.Core;

public sealed record ClassificationPrediction(int ClassIndex, float Confidence);

public sealed class OnnxClassifier : IDisposable
{
    private readonly InferenceSession? _session;
    private readonly string? _inputName;

    public bool IsReady => _session is not null;

    public OnnxClassifier(string? modelPath)
    {
        if (string.IsNullOrWhiteSpace(modelPath) || !File.Exists(modelPath))
            return;

        try
        {
            _session = new InferenceSession(modelPath);
            _inputName = _session.InputMetadata.Keys.FirstOrDefault();
        }
        catch
        {
            // C8: Missing or incompatible model must never block startup
            _session?.Dispose();
            _session = null;
        }
    }

    public ClassificationPrediction? PredictRgbNchw(float[] nchwData, int height, int width)
    {
        if (_session is null || _inputName is null || nchwData.Length != 3 * height * width)
            return null;

        var tensor = new DenseTensor<float>(nchwData, new[] { 1, 3, height, width });
        var inputs = new List<NamedOnnxValue> { NamedOnnxValue.CreateFromTensor(_inputName, tensor) };
        using var results = _session.Run(inputs);
        var logits = results.First().AsEnumerable<float>().ToArray();
        return SoftmaxArgMax(logits);
    }

    public static ClassificationPrediction SoftmaxArgMax(IReadOnlyList<float> logits)
    {
        if (logits.Count == 0)
            return new ClassificationPrediction(-1, 0f);

        var maxLogit = logits[0];
        var bestIdx = 0;
        for (var i = 1; i < logits.Count; i++)
        {
            if (logits[i] > maxLogit)
            {
                maxLogit = logits[i];
                bestIdx = i;
            }
        }

        double sumExp = 0.0;
        for (var i = 0; i < logits.Count; i++)
            sumExp += Math.Exp(logits[i] - maxLogit);

        var conf = (float)(1.0 / sumExp);
        return new ClassificationPrediction(bestIdx, conf);
    }

    public void Dispose() => _session?.Dispose();
}
