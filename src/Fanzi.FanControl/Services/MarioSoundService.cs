using Avalonia.Platform;
using System;
using System.Collections.Concurrent;
using System.IO;
using System.Runtime.InteropServices;

namespace Fanzi.FanControl.Services;

/// <summary>
/// v9.1.0 Ionity Super-Mario &amp; Cyber UI Sound Effects Engine.
/// Uses the official Ionity Mario .wav clips from Ionity-Global-Pty-Ltd/ionity-today (assets/sfx/smb_*.wav)
/// with exact Ionity UI sound relations:
/// - Hover over buttons/tabs/sensing tiles → Coin (throttled, gentle 35% trim)
/// - Click interactive control / dropdown → Jump
/// - Boost / Autopilot / Apply / Transform → Power-Up
/// - Clean / Fix / Save / Benchmark Done → 1-Up
/// - Tab Warp / Pullout / Ball Minimize &amp; Expand → Pipe
/// - Kill / Block / Clear / Stop → Stomp
/// - Open Gear / Tour / Command Palette → Power-Up Appears
/// - Thermal Alert / Emergency → Bump
/// Plays asynchronously from memory via Win32 winmm.dll PlaySound with zero temp files and software PCM gain scaling.
/// </summary>
public static class MarioSoundService
{
    public const string PackMario = "MarioPack";
    public const string PackSubtle = "SubtleClips";
    public const string PackMuted = "Muted";

    private const uint SND_ASYNC = 0x0001;
    private const uint SND_NODEFAULT = 0x0002;
    private const uint SND_MEMORY = 0x0004;
    private const uint SND_NOSTOP = 0x0010;

    [DllImport("winmm.dll", SetLastError = false)]
    private static extern bool PlaySound(byte[]? pszSound, IntPtr hmod, uint fdwSound);

    private static readonly ConcurrentDictionary<string, byte[]> RawClips = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, byte[]> ScaledCache = new(StringComparer.OrdinalIgnoreCase);

    // Pinned buffer reference so GC never moves active SND_MEMORY buffer while winmm reads it
    private static GCHandle _activeHandle;
    private static readonly object PlayLock = new();
    private static long _lastHoverTickMs;
    private static long _lastPlayTickMs;

    public static bool Enabled { get; set; } = true;
    public static bool HoverCoinEnabled { get; set; } = true;
    public static string SoundPack { get; set; } = PackMario;
    public static double MasterVolume { get; set; } = 0.28; // Gentle premium trim matching Ionity mario.js

    private static bool IsSilentTestEnvironment =>
        Environment.GetEnvironmentVariable("FANZI_RENDER_TESTS") == "1";

    public static void PlayHoverCoin()
    {
        if (!Enabled || !HoverCoinEnabled || SoundPack == PackMuted || IsSilentTestEnvironment) return;
        long now = Environment.TickCount64;
        if (now - _lastHoverTickMs < 95) return;
        _lastHoverTickMs = now;
        Play("coin", relativeGain: 0.38, noStopImportant: true);
    }

    public static void Play(string effectName, double relativeGain = 0.65, bool noStopImportant = false)
    {
        if (!Enabled || SoundPack == PackMuted || !OperatingSystem.IsWindows() || IsSilentTestEnvironment)
            return;

        if (SoundPack == PackSubtle && effectName is not ("coin" or "jump"))
            relativeGain *= 0.55;

        string fileName = MapEffectToWav(effectName);
        double effectiveGain = Math.Clamp(MasterVolume * relativeGain, 0.02, 1.0);
        int gainBucket = (int)Math.Round(effectiveGain * 25.0); // 4% steps cached
        if (gainBucket <= 0) return;

        long now = Environment.TickCount64;
        if (noStopImportant && now - _lastPlayTickMs < 180) return;

        try
        {
            string cacheKey = $"{fileName}:{gainBucket}";
            byte[] scaledWav = ScaledCache.GetOrAdd(cacheKey, _ =>
            {
                byte[]? raw = LoadRawWav(fileName);
                return raw is null ? Array.Empty<byte>() : ScaleWavPcmGain(raw, gainBucket / 25.0);
            });

            if (scaledWav.Length < 44) return;

            lock (PlayLock)
            {
                if (!noStopImportant)
                    _lastPlayTickMs = now;

                if (_activeHandle.IsAllocated)
                    _activeHandle.Free();

                _activeHandle = GCHandle.Alloc(scaledWav, GCHandleType.Pinned);
                uint flags = SND_MEMORY | SND_ASYNC | SND_NODEFAULT | (noStopImportant ? SND_NOSTOP : 0u);
                PlaySound(scaledWav, IntPtr.Zero, flags);
            }
        }
        catch
        {
            // Audio device unavailable (e.g. RDP muted session) — fail silently.
        }
    }

    public static string MapEffectToWav(string effectName) => (effectName ?? "jump").Trim().ToLowerInvariant() switch
    {
        "coin" => "smb_coin.wav",
        "jump" or "click" => "smb_jump-small.wav",
        "powerup" or "boost" or "apply" => "smb_powerup.wav",
        "appear" or "gear" or "tour" => "smb_powerup_appears.wav",
        "bump" or "alert" or "warn" => "smb_bump.wav",
        "stomp" or "kill" or "clear" => "smb_stomp.wav",
        "1up" or "oneup" or "clean" or "success" => "smb_1-up.wav",
        "pipe" or "tab" or "ball" or "warp" => "smb_pipe.wav",
        _ => "smb_jump-small.wav"
    };

    public static byte[]? LoadRawWav(string fileName)
    {
        if (RawClips.TryGetValue(fileName, out var cached))
            return cached;

        try
        {
            var uri = new Uri($"avares://Fanzi.FanControl/Assets/Sfx/{fileName}");
            if (AssetLoader.Exists(uri))
            {
                using var stream = AssetLoader.Open(uri);
                using var ms = new MemoryStream();
                stream.CopyTo(ms);
                var arr = ms.ToArray();
                RawClips[fileName] = arr;
                return arr;
            }
        }
        catch { }

        try
        {
            string diskPath = Path.Combine(AppContext.BaseDirectory, "Assets", "Sfx", fileName);
            if (File.Exists(diskPath))
            {
                var arr = File.ReadAllBytes(diskPath);
                RawClips[fileName] = arr;
                return arr;
            }
        }
        catch { }

        return null;
    }

    /// <summary>Scales 8-bit unsigned or 16-bit signed PCM WAV sample amplitude in memory without mutating headers.</summary>
    public static byte[] ScaleWavPcmGain(byte[] wav, double gain)
    {
        if (wav.Length < 44 || Math.Abs(gain - 1.0) < 0.01)
            return wav;

        byte[] copy = (byte[])wav.Clone();
        // Locate 'fmt ' and 'data' chunks safely
        int pos = 12;
        int bitsPerSample = 16;
        int audioFormat = 1;
        while (pos + 8 <= copy.Length)
        {
            string chunkId = System.Text.Encoding.ASCII.GetString(copy, pos, 4);
            int chunkSize = BitConverter.ToInt32(copy, pos + 4);
            if (chunkSize < 0 || pos + 8 + chunkSize > copy.Length) break;

            if (chunkId == "fmt " && chunkSize >= 16)
            {
                audioFormat = BitConverter.ToUInt16(copy, pos + 8);
                bitsPerSample = BitConverter.ToUInt16(copy, pos + 22);
            }
            else if (chunkId == "data" && audioFormat == 1)
            {
                int start = pos + 8;
                int end = start + chunkSize;
                if (bitsPerSample == 16)
                {
                    for (int i = start; i + 1 < end; i += 2)
                    {
                        short sample = BitConverter.ToInt16(copy, i);
                        int scaled = (int)Math.Round(sample * gain);
                        short clamped = (short)Math.Clamp(scaled, short.MinValue, short.MaxValue);
                        copy[i] = (byte)(clamped & 0xFF);
                        copy[i + 1] = (byte)((clamped >> 8) & 0xFF);
                    }
                }
                else if (bitsPerSample == 8)
                {
                    for (int i = start; i < end; i++)
                    {
                        int centered = copy[i] - 128;
                        int scaled = 128 + (int)Math.Round(centered * gain);
                        copy[i] = (byte)Math.Clamp(scaled, 0, 255);
                    }
                }
                break;
            }
            pos += 8 + chunkSize + (chunkSize % 2);
        }
        return copy;
    }
}
