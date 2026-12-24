using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Web.Script.Serialization;
using NAudio.Wave;

namespace DeskCaption.Tests
{
    /// speech_en_ko_en.wav: three FLEURS sentences (Google, CC BY 4.0) with pauses, plus the speech probabilities the
    /// official Silero implementation gives for it.
    static class Fixture
    {
        public static string PathOf(string name) => Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Fixtures", name);

        public static readonly Dictionary<string, object> Info = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(
            File.ReadAllText(PathOf("speech_en_ko_en.json"))
        );
        public static float[] Probabilities =>
            ((System.Collections.ArrayList)Info["silero_probabilities"]).Cast<object>().Select(Convert.ToSingle).ToArray();
        public static readonly Lazy<float[]> Speech = new Lazy<float[]>(() => Read(PathOf("speech_en_ko_en.wav")));

        static float[] Read(string path)
        {
            using (var r = new WaveFileReader(path))
            {
                var bytes = new byte[r.Length];
                int n = r.Read(bytes, 0, bytes.Length);
                var x = new float[n / 2];
                for (int i = 0; i < x.Length; i++)
                    x[i] = BitConverter.ToInt16(bytes, i * 2) / 32768f;
                return x;
            }
        }
    }
}
