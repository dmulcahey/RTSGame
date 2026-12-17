#nullable enable
using System;
using System.Collections;
using System.IO;
using System.Threading;
using UnityEngine;

namespace Crossing
{
    // An opt-in, in-process tap on the AudioListener bus. No microphone,
    // system audio or disk access from the real-time callback.
    internal sealed class AudioReview : MonoBehaviour
    {
        private float[] samples = Array.Empty<float>();
        private int rate, channels, size;
        private volatile bool active;
        public int Frames => Volatile.Read(ref size) / 2;
        public int Rate => rate;

        internal void Begin()
        {
            rate = AudioSettings.outputSampleRate;
            samples = new float[rate * 2 * 22];
            active = true;
        }

        private void OnAudioFilterRead(float[] data, int count)
        {
            if (!active) return;
            channels = count;
            int offset = size;
            int write = Math.Min(samples.Length - offset, data.Length);
            Array.Copy(data, 0, samples, offset, write);
            Volatile.Write(ref size, offset + write);
        }

        internal void Save(int switchAt)
        {
            active = false;
            if (channels != 2 || Frames < 18 * rate)
                throw new InvalidOperationException($"Inadequate listener capture {Frames} frames, {channels} channels");
            string root = Path.GetFullPath("Logs/Audio");
            Directory.CreateDirectory(root);
            Write(Path.Combine(root, "opening.wav"), 0, rate * 6);
            Write(Path.Combine(root, "crossing.wav"), switchAt, rate * 12);
            Debug.Log($"AUDIO VERIFIED {Frames} stereo frames at {rate} Hz, busy starts at {switchAt}");
        }

        private void Write(string path, int startFrame, int frames)
        {
            int length = frames * 4;
            using var output = new BinaryWriter(File.Create(path));
            void Code(string text) => output.Write(System.Text.Encoding.ASCII.GetBytes(text));
            Code("RIFF"); output.Write(length + 36); Code("WAVE");
            Code("fmt "); output.Write(16); output.Write((short)1); output.Write((short)2);
            output.Write(rate); output.Write(rate * 4); output.Write((short)4); output.Write((short)16);
            Code("data"); output.Write(length);
            for (int i = 0; i < frames * 2; i++)
            {
                float value = samples[startFrame * 2 + i];
                if (float.IsNaN(value) || Math.Abs(value) >= 1)
                    throw new InvalidDataException($"Invalid listener level at sample {i}");
                output.Write((short)Math.Round(value * 32767));
            }
        }
    }

    public sealed partial class CommandPost
    {
        private IEnumerator RecordMix()
        {
            var recorder = gameObject.AddComponent<AudioReview>();
            yield return new WaitForSecondsRealtime(.4f);
            recorder.Begin();
            double deadline = Time.realtimeSinceStartupAsDouble + 29;
            while (recorder.Frames < recorder.Rate * 6 && Clock < deadline) yield return null;
            int switchAt = recorder.Frames;
            Follow(0);
            Shelter();
            Dispatch();
            while (recorder.Frames < switchAt + recorder.Rate * 12 && Clock < deadline) yield return null;
            try
            {
                recorder.Save(switchAt);
                Application.Quit();
            }
            catch (Exception error)
            {
                Debug.LogException(error);
                Application.Quit(2);
            }
        }
    }
}
