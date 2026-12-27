using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;

namespace AstroHybrid.App.Services
{
    // Progress of one shader preparation (all its passes) from the helper's output: Kyty prints
    //   "Shader precompile: replaying 772 permutations of 727 sources on 14 threads"
    //   "Shader precompile: 340/772 (44%): ..."            "Shader precompile: done, 772/772: ..."
    //   "Pipeline list: 1510 pipelines queued for the replay (...)"
    //   "Pipeline replay: 379/1510 (25%): 379 built, 0 known, ..."   "Pipeline journal: replay done after ..."
    //   "Prepare shaders: done in 19.1 s (...)"
    // A pass is mostly pipeline builds: shaders count for a sixth of it, pipelines (with the compute and
    // ray-tracing pipelines built alongside) for the rest. The first pass (the shipped list) does most of the
    // work; a later list mostly finds its pipelines already in the driver cache (measured on an RTX 5070 Ti:
    // 93 s for the first list, 2 s for the hybrid list), so a later pass counts for a fifth of the first in the
    // bar and in the time left. The time left uses the rate of the passes so far; a pass that resumes an
    // interrupted preparation skips what it saved and goes faster.
    public sealed class ShaderPrepProgress
    {
        private const double ShaderShare = 1.0 / 6.0;
        private const double LaterPassShare = 0.2;
        // The advanced list after the normal ones: most of its pipelines are new (stretches the normal lists do not
        // reach), so it weighs more than a later normal pass. Its own rate replaces the estimate once it runs.
        public const double AdvancedPassShare = 0.5;

        private static readonly Regex ShaderPlan = new Regex(@"^Shader precompile: replaying (\d+) permutations", RegexOptions.CultureInvariant);
        private static readonly Regex ShaderStep = new Regex(@"^Shader precompile: (?:done, )?(\d+)/(\d+)", RegexOptions.CultureInvariant);
        private static readonly Regex PipelinePlan = new Regex(@"^Pipeline list: (\d+) pipelines queued for the replay", RegexOptions.CultureInvariant);
        private static readonly Regex PipelineStep = new Regex(@"^Pipeline replay: (\d+)/(\d+)", RegexOptions.CultureInvariant);

        private readonly int _passes;
        private readonly double[] _weights;
        private int _pass;
        private long _shadersDone, _shadersTotal, _pipelinesDone, _pipelinesTotal;
        private bool _shadersFinished, _pipelinesFinished, _passFinished;
        private TimeSpan _passStart;
        private TimeSpan _finishedPassesTime;
        private int _finishedPasses;

        public ShaderPrepProgress(int passes) : this(DefaultWeights(Math.Max(1, passes))) { }

        // One weight per pass, relative to the first (1.0); WeightsFor gives them for a preparation's lists.
        public ShaderPrepProgress(IReadOnlyList<double> weights)
        {
            _passes = Math.Max(1, weights.Count);
            _weights = new double[_passes];
            for (var i = 0; i < _passes; i++) _weights[i] = i < weights.Count && weights[i] > 0 ? weights[i] : (i == 0 ? 1.0 : LaterPassShare);
        }

        private static double[] DefaultWeights(int passes)
        {
            var weights = new double[passes];
            for (var i = 0; i < passes; i++) weights[i] = i == 0 ? 1.0 : LaterPassShare;
            return weights;
        }

        // The first pass is 1; a later normal list a fifth of it; the advanced list AdvancedPassShare.
        public static double[] WeightsFor(IReadOnlyList<string> lists)
        {
            var weights = new double[Math.Max(1, lists.Count)];
            for (var i = 0; i < weights.Length; i++)
            {
                var advanced = i < lists.Count && string.Equals(lists[i], ShaderPrep.AdvancedListSetting, StringComparison.OrdinalIgnoreCase);
                weights[i] = i == 0 ? 1.0 : advanced ? AdvancedPassShare : LaterPassShare;
            }
            return weights;
        }

        public int Passes => _passes;

        // Zero-based pass now running.
        public int Pass => _pass;

        // What the preparation is doing, for the window's status line.
        public string Status { get; private set; } = "Starting shader preparation...";

        public void StartPass(int pass, TimeSpan elapsed)
        {
            if (pass > _pass && !_passFinished)
            {
                // The previous pass ended without its done line (a failed helper): count it as finished.
                FinishPass(elapsed);
            }
            _pass = Math.Min(Math.Max(0, pass), _passes - 1);
            _passStart = elapsed;
            _shadersDone = _shadersTotal = _pipelinesDone = _pipelinesTotal = 0;
            _shadersFinished = _pipelinesFinished = _passFinished = false;
            Status = WithPass("Starting shader preparation...");
        }

        // Reads one helper line; true when the progress changed.
        public bool Update(string line, TimeSpan elapsed)
        {
            if (string.IsNullOrEmpty(line)) return false;
            Match m;
            if ((m = ShaderPlan.Match(line)).Success)
            {
                _shadersTotal = Parse(m.Groups[1].Value);
                Status = WithPass($"Compiling shaders: 0 of {_shadersTotal}");
                return true;
            }
            if ((m = ShaderStep.Match(line)).Success)
            {
                _shadersDone = Parse(m.Groups[1].Value);
                _shadersTotal = Math.Max(_shadersTotal, Parse(m.Groups[2].Value));
                _shadersFinished = line.StartsWith("Shader precompile: done", StringComparison.Ordinal);
                Status = WithPass($"Compiling shaders: {_shadersDone} of {_shadersTotal}");
                return true;
            }
            if ((m = PipelinePlan.Match(line)).Success)
            {
                _pipelinesTotal = Parse(m.Groups[1].Value);
                return true;
            }
            if ((m = PipelineStep.Match(line)).Success)
            {
                _shadersFinished = true;
                _pipelinesDone = Parse(m.Groups[1].Value);
                _pipelinesTotal = Math.Max(_pipelinesTotal, Parse(m.Groups[2].Value));
                Status = WithPass($"Building pipelines: {_pipelinesDone} of {_pipelinesTotal}");
                return true;
            }
            if (line.StartsWith("Pipeline journal: replay done", StringComparison.Ordinal))
            {
                _shadersFinished = _pipelinesFinished = true;
                _pipelinesDone = _pipelinesTotal;
                Status = WithPass("Finishing ray-tracing and compute pipelines, saving the cache...");
                return true;
            }
            if (ShaderPrep.IsDone(line))
            {
                FinishPass(elapsed);
                Status = WithPass("Pass complete");
                return true;
            }
            return false;
        }

        // 0..1 over every pass.
        public double Fraction =>
            Math.Min(1.0, (WeightBefore(_pass) + Weight(_pass) * (_passFinished ? 1.0 : PassFraction())) / TotalWeight);

        // Time left, or null until there is enough to go on (a few percent and ten seconds).
        public TimeSpan? Remaining(TimeSpan elapsed)
        {
            var fraction = Fraction;
            if (fraction >= 1.0) return TimeSpan.Zero;
            var inPass = (elapsed - _passStart).TotalSeconds;
            var passFraction = _passFinished ? 1.0 : PassFraction();
            double currentLeft;
            double perWeight; // seconds per unit of pass weight (the first pass is 1)
            var finishedWeight = _passFinished ? WeightBefore(_pass) + Weight(_pass) : WeightBefore(_pass);
            if (!_passFinished && passFraction >= 0.03 && inPass >= 10)
            {
                var projected = inPass / passFraction;
                currentLeft = projected - inPass;
                perWeight = (_finishedPassesTime.TotalSeconds + projected) / (finishedWeight + Weight(_pass));
            }
            else if (_finishedPasses > 0 && finishedWeight > 0)
            {
                perWeight = _finishedPassesTime.TotalSeconds / finishedWeight;
                currentLeft = _passFinished ? 0.0 : Math.Max(0.0, perWeight * Weight(_pass) - inPass);
            }
            else
            {
                return null;
            }
            var weightAfter = Math.Max(0.0, TotalWeight - WeightBefore(_pass) - Weight(_pass));
            return TimeSpan.FromSeconds(currentLeft + perWeight * weightAfter);
        }

        // "1:05 left", "about 12 min left".
        public static string FormatRemaining(TimeSpan? remaining)
        {
            if (remaining == null) return "estimating time left...";
            var value = remaining.Value;
            if (value.TotalSeconds < 60) return "less than a minute left";
            if (value.TotalMinutes < 10) return $"about {(int)value.TotalMinutes}:{value.Seconds:00} left";
            return $"about {(int)Math.Round(value.TotalMinutes)} min left";
        }

        private double Weight(int pass) => _weights[Math.Min(Math.Max(0, pass), _passes - 1)];

        private double WeightBefore(int pass)
        {
            var sum = 0.0;
            for (var i = 0; i < Math.Min(pass, _passes); i++) sum += _weights[i];
            return sum;
        }

        private double TotalWeight => WeightBefore(_passes - 1) + Weight(_passes - 1);

        private double PassFraction()
        {
            var shaders = _shadersFinished ? 1.0 : _shadersTotal > 0 ? (double)_shadersDone / _shadersTotal : 0.0;
            var pipelines = _pipelinesFinished ? 1.0 : _pipelinesTotal > 0 ? (double)_pipelinesDone / _pipelinesTotal : 0.0;
            // Saving and the last ray-tracing kernels after the replay: hold back the last percent.
            return Math.Min(0.99, ShaderShare * shaders + (1.0 - ShaderShare) * pipelines);
        }

        private void FinishPass(TimeSpan elapsed)
        {
            if (_passFinished) return;
            _passFinished = true;
            _finishedPasses = Math.Min(_passes, _finishedPasses + 1);
            _finishedPassesTime += elapsed - _passStart;
        }

        private string WithPass(string text) => _passes > 1 ? $"{text} (pass {_pass + 1} of {_passes})" : text;

        private static long Parse(string text) =>
            long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : 0;
    }
}
