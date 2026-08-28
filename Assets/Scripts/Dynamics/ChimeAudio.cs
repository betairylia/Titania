using System;
using System.Collections.Generic;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;

namespace Dynamics
{
    /// <summary>Data-only FM instrument settings that can be reused by other Burst waveform jobs.</summary>
    [Serializable]
    public struct FmInstrumentSettings : IEquatable<FmInstrumentSettings>
    {
        [Min(0.01f)]
        [Tooltip("Length of each generated note, in seconds.")]
        public float Duration;

        [Range(0f, 1f)]
        [Tooltip("Peak waveform volume before Unity applies 3D attenuation.")]
        public float Amplitude;

        [Min(0f)]
        [Tooltip("Modulator frequency divided by the note frequency. This changes the harmonic character.")]
        public float ModulatorRatio;

        [Range(0f, 20f)]
        [Tooltip("FM modulation depth. Higher values make the sound brighter and more complex.")]
        public float ModulationIndex;

        [Min(0f)]
        [Tooltip("Time for the note to reach full volume, in seconds.")]
        public float Attack;

        [Min(0f)]
        [Tooltip("Time for the note to fade out, in seconds.")]
        public float Release;

        public static FmInstrumentSettings BasicChime => new FmInstrumentSettings
        {
            Duration = 0.5f,
            Amplitude = 0.2f,
            ModulatorRatio = 2f,
            ModulationIndex = 2f,
            Attack = 0.01f,
            Release = 0.2f
        };

        public bool Equals(FmInstrumentSettings other)
        {
            return Duration.Equals(other.Duration)
                   && Amplitude.Equals(other.Amplitude)
                   && ModulatorRatio.Equals(other.ModulatorRatio)
                   && ModulationIndex.Equals(other.ModulationIndex)
                   && Attack.Equals(other.Attack)
                   && Release.Equals(other.Release);
        }
    }

    /// <summary>Creates one mono FM waveform. Unity audio objects consume its output on the main thread.</summary>
    [BurstCompile(FloatMode = FloatMode.Fast, FloatPrecision = FloatPrecision.Low)]
    public struct FmWaveformJob : IJobParallelFor
    {
        [WriteOnly] public NativeArray<float> Samples;
        public FmInstrumentSettings Instrument;
        public float Frequency;
        public int SampleRate;

        public void Execute(int index)
        {
            float time = index / (float)SampleRate;
            float attack = math.saturate(time / math.max(Instrument.Attack, 0.0001f));
            float release = math.saturate((Instrument.Duration - time) /
                                          math.max(Instrument.Release, 0.0001f));
            float envelope = attack * release;
            float carrierPhase = 2f * math.PI * Frequency * time;
            float modulator = math.sin(carrierPhase * Instrument.ModulatorRatio);
            Samples[index] = Instrument.Amplitude * envelope *
                             math.sin(carrierPhase + Instrument.ModulationIndex * envelope * modulator);
        }
    }

    /// <summary>
    /// Converts chime note events into cached mono clips and plays them through pooled 3D sources.
    /// Waveforms run in Burst jobs. Every Unity audio API call runs from <see cref="Update"/>.
    /// </summary>
    public sealed class ChimeAudioSystem : IDisposable
    {
        private const double MinimumFrequency = 20.0;
        private const double MaximumFrequency = 20000.0;
        private const int MaximumVoices = 128;
        private const int MaximumCachedClips = 256;

        private sealed class PendingClip
        {
            public NativeArray<float> Samples;
            public JobHandle Handle;
            public readonly List<Vector3> Positions = new List<Vector3>();
        }

        private FmInstrumentSettings instrument;
        private float baseFrequency;
        private readonly int sampleRate;
        private readonly GameObject root;
        private readonly Dictionary<ushort, AudioClip> clips = new Dictionary<ushort, AudioClip>();
        private readonly Queue<ushort> clipOrder = new Queue<ushort>();
        private readonly Dictionary<ushort, PendingClip> pending = new Dictionary<ushort, PendingClip>();
        private readonly List<ushort> completedKeys = new List<ushort>();
        private readonly List<AudioSource> sources = new List<AudioSource>();
        private int nextSource;

        public ChimeAudioSystem(float baseFrequency, FmInstrumentSettings instrument)
        {
            this.baseFrequency = baseFrequency;
            this.instrument = instrument;
            sampleRate = AudioSettings.outputSampleRate;
            root = new GameObject("Wireworld Chime Audio");
        }

        public void SetInstrument(float newBaseFrequency, FmInstrumentSettings newInstrument)
        {
            if (baseFrequency.Equals(newBaseFrequency) && instrument.Equals(newInstrument))
            {
                return;
            }

            baseFrequency = newBaseFrequency;
            instrument = newInstrument;
            ResetGeneratedAudio(replayPendingNotes: true);
        }

        public void Play(short meta, float3 worldPosition)
        {
            ushort noteKey = (ushort)((ushort)meta & ChimeMeta.DataMask);
            Vector3 position = new Vector3(worldPosition.x, worldPosition.y, worldPosition.z);

            if (clips.TryGetValue(noteKey, out AudioClip clip))
            {
                PlayClip(clip, position);
                return;
            }

            if (pending.TryGetValue(noteKey, out PendingClip existing))
            {
                existing.Positions.Add(position);
                return;
            }

            double frequency = FoldIntoAudibleRange(ChimeMeta.Frequency(meta, baseFrequency));
            int sampleCount = math.max(1, (int)math.ceil(instrument.Duration * sampleRate));
            var samples = new NativeArray<float>(sampleCount, Allocator.Persistent,
                NativeArrayOptions.UninitializedMemory);
            var job = new FmWaveformJob
            {
                Samples = samples,
                Instrument = instrument,
                Frequency = (float)frequency,
                SampleRate = sampleRate
            };

            var created = new PendingClip
            {
                Samples = samples,
                Handle = job.Schedule(sampleCount, 256)
            };
            created.Positions.Add(position);
            pending.Add(noteKey, created);
        }

        public void Update()
        {
            completedKeys.Clear();
            foreach (KeyValuePair<ushort, PendingClip> pair in pending)
            {
                if (pair.Value.Handle.IsCompleted)
                {
                    completedKeys.Add(pair.Key);
                }
            }

            for (int i = 0; i < completedKeys.Count; i++)
            {
                ushort key = completedKeys[i];
                PendingClip item = pending[key];
                item.Handle.Complete();

                var managedSamples = new float[item.Samples.Length];
                item.Samples.CopyTo(managedSamples);
                item.Samples.Dispose();

                AudioClip clip = AudioClip.Create($"Chime {key:X4}", managedSamples.Length, 1,
                    sampleRate, stream: false);
                clip.SetData(managedSamples, 0);
                EvictOldClip();
                clips.Add(key, clip);
                clipOrder.Enqueue(key);
                pending.Remove(key);

                for (int positionIndex = 0; positionIndex < item.Positions.Count; positionIndex++)
                {
                    PlayClip(clip, item.Positions[positionIndex]);
                }
            }
        }

        private void EvictOldClip()
        {
            int attempts = clipOrder.Count;
            while (clips.Count >= MaximumCachedClips && attempts-- > 0)
            {
                ushort key = clipOrder.Dequeue();
                AudioClip candidate = clips[key];
                bool isPlaying = false;
                for (int i = 0; i < sources.Count; i++)
                {
                    if (sources[i].isPlaying && sources[i].clip == candidate)
                    {
                        isPlaying = true;
                        break;
                    }
                }

                if (isPlaying)
                {
                    clipOrder.Enqueue(key);
                    continue;
                }

                clips.Remove(key);
                UnityEngine.Object.Destroy(candidate);
                return;
            }
        }

        private void PlayClip(AudioClip clip, Vector3 position)
        {
            AudioSource source = GetSource();
            source.transform.position = position;
            source.clip = clip;
            source.Play();
        }

        private AudioSource GetSource()
        {
            for (int i = 0; i < sources.Count; i++)
            {
                if (!sources[i].isPlaying)
                {
                    return sources[i];
                }
            }

            if (sources.Count < MaximumVoices)
            {
                var sourceObject = new GameObject($"Voice {sources.Count + 1}");
                sourceObject.transform.SetParent(root.transform, worldPositionStays: false);
                AudioSource source = sourceObject.AddComponent<AudioSource>();
                source.playOnAwake = false;
                source.spatialBlend = 1f;
                source.dopplerLevel = 0f;
                source.rolloffMode = AudioRolloffMode.Logarithmic;
                source.minDistance = 2f;
                source.maxDistance = 64f;
                sources.Add(source);
                return source;
            }

            AudioSource reused = sources[nextSource];
            nextSource = (nextSource + 1) % sources.Count;
            reused.Stop();
            return reused;
        }

        private static double FoldIntoAudibleRange(double frequency)
        {
            while (frequency < MinimumFrequency)
            {
                frequency *= 2.0;
            }

            while (frequency > MaximumFrequency)
            {
                frequency *= 0.5;
            }

            return frequency;
        }

        private void ResetGeneratedAudio(bool replayPendingNotes)
        {
            var replay = replayPendingNotes
                ? new List<KeyValuePair<ushort, List<Vector3>>>(pending.Count)
                : null;

            for (int i = 0; i < sources.Count; i++)
            {
                sources[i].Stop();
                sources[i].clip = null;
            }

            foreach (PendingClip item in pending.Values)
            {
                item.Handle.Complete();
                if (item.Samples.IsCreated)
                {
                    item.Samples.Dispose();
                }
            }

            if (replay != null)
            {
                foreach (KeyValuePair<ushort, PendingClip> pair in pending)
                {
                    replay.Add(new KeyValuePair<ushort, List<Vector3>>(
                        pair.Key, new List<Vector3>(pair.Value.Positions)));
                }
            }
            pending.Clear();

            foreach (AudioClip clip in clips.Values)
            {
                UnityEngine.Object.Destroy(clip);
            }
            clips.Clear();
            clipOrder.Clear();

            if (replay != null)
            {
                for (int i = 0; i < replay.Count; i++)
                {
                    KeyValuePair<ushort, List<Vector3>> note = replay[i];
                    for (int positionIndex = 0; positionIndex < note.Value.Count; positionIndex++)
                    {
                        Play((short)note.Key, note.Value[positionIndex]);
                    }
                }
            }
        }

        public void Dispose()
        {
            ResetGeneratedAudio(replayPendingNotes: false);

            if (root != null)
            {
                UnityEngine.Object.Destroy(root);
            }
        }
    }
}
