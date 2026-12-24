using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

namespace DeskCaption.Audio
{
    /// Speech probability for a 32 ms window. Implemented by <see cref="SileroVad"/>; tests use scripted ones.
    public interface IVoiceDetector
    {
        /// <param name="window">512 samples of 16 kHz mono audio in -1..1.</param>
        float Probability(float[] window);
        void Reset();
    }

    /// Silero VAD (MIT, https://github.com/snakers4/silero-vad), 16 kHz model, evaluated in plain C# with the official
    /// weights (silero_vad_16k.safetensors) embedded in the assembly. No ONNX Runtime, so nothing native to ship and the
    /// same code runs on any CPU. Parity with the reference implementation is covered by tests (SileroVadTests).
    ///
    /// One window: 64 samples of context + 512 new samples, reflect-padded by 64 on the right -> STFT as a convolution
    /// (258 filters of 256, step 128 = 4 frames of 129 magnitudes) -> four 3-tap convolutions with ReLU (steps 1,2,2,1)
    /// -> LSTM cell of 128 -> 1x1 convolution -> sigmoid.
    public sealed class SileroVad : IVoiceDetector
    {
        public const int SampleRate = 16000,
            Window = 512;
        const int Context = 64,
            PadRight = 64,
            Fft = 256,
            Hop = 128,
            Bins = 129,
            Hidden = 128;

        static readonly Lazy<Dictionary<string, float[]>> Weights = new Lazy<Dictionary<string, float[]>>(LoadWeights);

        readonly float[] stft,
            w1,
            b1,
            w2,
            b2,
            w3,
            b3,
            w4,
            b4,
            wih,
            whh,
            bih,
            bhh,
            wOut;
        readonly float bOut;
        readonly float[] input = new float[Context + Window + PadRight];
        readonly float[] h = new float[Hidden],
            c = new float[Hidden];
        readonly float[] gates = new float[4 * Hidden];

        public SileroVad()
        {
            var w = Weights.Value;
            stft = w["stft_conv.weight"];
            w1 = w["conv1.weight"];
            b1 = w["conv1.bias"];
            w2 = w["conv2.weight"];
            b2 = w["conv2.bias"];
            w3 = w["conv3.weight"];
            b3 = w["conv3.bias"];
            w4 = w["conv4.weight"];
            b4 = w["conv4.bias"];
            wih = w["lstm_cell.weight_ih"];
            whh = w["lstm_cell.weight_hh"];
            bih = w["lstm_cell.bias_ih"];
            bhh = w["lstm_cell.bias_hh"];
            wOut = w["final_conv.weight"];
            bOut = w["final_conv.bias"][0];
        }

        public void Reset()
        {
            Array.Clear(input, 0, input.Length);
            Array.Clear(h, 0, h.Length);
            Array.Clear(c, 0, c.Length);
        }

        public float Probability(float[] window)
        {
            if (window == null || window.Length != Window)
                throw new ArgumentException($"expected {Window} samples", nameof(window));
            // the first Context samples already hold the end of the previous window
            Array.Copy(window, 0, input, Context, Window);
            int end = Context + Window;
            for (int i = 0; i < PadRight; i++)
                input[end + i] = input[end - 2 - i]; // reflect

            int frames = (input.Length - Fft) / Hop + 1; // 4
            var mag = new float[Bins * frames];
            for (int f = 0; f < frames; f++)
            for (int k = 0; k < Bins; k++)
            {
                float re = Dot(stft, k * Fft, input, f * Hop, Fft),
                    im = Dot(stft, (k + Bins) * Fft, input, f * Hop, Fft);
                mag[k * frames + f] = (float)Math.Sqrt(re * re + im * im);
            }

            var x = ConvRelu(mag, Bins, frames, w1, b1, 128, 1, out int n);
            x = ConvRelu(x, 128, n, w2, b2, 64, 2, out n);
            x = ConvRelu(x, 64, n, w3, b3, 64, 2, out n);
            x = ConvRelu(x, 64, n, w4, b4, 128, 1, out n);
            // n is 1 here: the LSTM sees one step per window
            Lstm(x);

            float y = bOut;
            for (int i = 0; i < Hidden; i++)
                if (h[i] > 0)
                    y += wOut[i] * h[i];
            Array.Copy(window, Window - Context, input, 0, Context);
            return Sigmoid(y);
        }

        static float Dot(float[] a, int ao, float[] b, int bo, int n)
        {
            float s0 = 0,
                s1 = 0,
                s2 = 0,
                s3 = 0;
            int i = 0;
            for (; i + 4 <= n; i += 4)
            {
                s0 += a[ao + i] * b[bo + i];
                s1 += a[ao + i + 1] * b[bo + i + 1];
                s2 += a[ao + i + 2] * b[bo + i + 2];
                s3 += a[ao + i + 3] * b[bo + i + 3];
            }
            for (; i < n; i++)
                s0 += a[ao + i] * b[bo + i];
            return s0 + s1 + s2 + s3;
        }

        /// 1-D convolution, kernel 3, zero padding 1, then ReLU. Layout: [channel * length + time].
        static float[] ConvRelu(float[] x, int inCh, int len, float[] w, float[] b, int outCh, int stride, out int outLen)
        {
            outLen = (len + 2 - 3) / stride + 1;
            var y = new float[outCh * outLen];
            for (int o = 0; o < outCh; o++)
            for (int t = 0; t < outLen; t++)
            {
                float s = b[o];
                int center = t * stride; // input index of the middle tap
                for (int i = 0; i < inCh; i++)
                {
                    int wi = (o * inCh + i) * 3,
                        xi = i * len + center;
                    if (center > 0)
                        s += w[wi] * x[xi - 1];
                    s += w[wi + 1] * x[xi];
                    if (center + 1 < len)
                        s += w[wi + 2] * x[xi + 1];
                }
                y[o * outLen + t] = s > 0 ? s : 0;
            }
            return y;
        }

        void Lstm(float[] x)
        {
            for (int g = 0; g < 4 * Hidden; g++)
                gates[g] = bih[g] + bhh[g] + Dot(wih, g * Hidden, x, 0, Hidden) + Dot(whh, g * Hidden, h, 0, Hidden);
            for (int i = 0; i < Hidden; i++) // PyTorch gate order: input, forget, cell, output
            {
                float ig = Sigmoid(gates[i]),
                    fg = Sigmoid(gates[Hidden + i]),
                    cg = (float)Math.Tanh(gates[2 * Hidden + i]),
                    og = Sigmoid(gates[3 * Hidden + i]);
                c[i] = fg * c[i] + ig * cg;
                h[i] = og * (float)Math.Tanh(c[i]);
            }
        }

        static float Sigmoid(float v) => (float)(1.0 / (1.0 + Math.Exp(-v)));

        /// Reads the safetensors container: 8-byte header length, JSON header, raw little-endian floats.
        static Dictionary<string, float[]> LoadWeights()
        {
            using (var s = typeof(SileroVad).Assembly.GetManifestResourceStream("silero_vad_16k.safetensors"))
            using (var r = new BinaryReader(s ?? throw new InvalidOperationException("speech detector weights are missing from the build")))
            {
                int headerLength = checked((int)r.ReadUInt64());
                var header = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(
                    Encoding.UTF8.GetString(r.ReadBytes(headerLength))
                );
                byte[] data = r.ReadBytes((int)(s.Length - 8 - headerLength));
                var weights = new Dictionary<string, float[]>();
                foreach (var kv in header)
                {
                    if (kv.Key == "__metadata__")
                        continue;
                    var offsets = (System.Collections.ArrayList)((Dictionary<string, object>)kv.Value)["data_offsets"];
                    int from = Convert.ToInt32(offsets[0]),
                        to = Convert.ToInt32(offsets[1]);
                    var values = new float[(to - from) / 4];
                    Buffer.BlockCopy(data, from, values, 0, to - from);
                    weights[kv.Key] = values;
                }
                return weights;
            }
        }
    }
}
