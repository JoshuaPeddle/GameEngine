using System.Runtime.InteropServices;
using GameEngine.Audio.Sdl;
using GameEngine.Core.Systems;

namespace GameEngine.Core.Tests.Integration;

public class SoundMixerTests
{
    private static byte[] Wav(short[] samples, int rate = SoundClip.Rate, short channels = 1)
    {
        using var buffer = new MemoryStream();
        using var writer = new BinaryWriter(buffer);
        writer.Write("RIFF"u8);
        writer.Write(36 + samples.Length * 2);
        writer.Write("WAVEfmt "u8);
        writer.Write(16);
        writer.Write((short)1);
        writer.Write(channels);
        writer.Write(rate);
        writer.Write(rate * channels * 2);
        writer.Write((short)(channels * 2));
        writer.Write((short)16);
        writer.Write("data"u8);
        writer.Write(samples.Length * 2);
        foreach (var sample in samples)
            writer.Write(sample);
        writer.Flush();
        return buffer.ToArray();
    }

    private static Task<SoundClip?> Clip(params short[] samples) => Task.FromResult<SoundClip?>(SoundClip.Decode(Wav(samples)));

    private static short[] Render(SoundMixer mixer, int frames)
    {
        var output = new short[frames * 2];
        mixer.Render(output);
        return output;
    }

    internal static byte[] Tone(double frequency, double seconds) => Wav([.. Enumerable.Range(0, (int)(seconds * SoundClip.Rate))
        .Select(index => (short)(Math.Sin(index * frequency * Math.Tau / SoundClip.Rate) * 20_000))]);

    [Test]
    public void VoicesAreAddedUpAtTheirVolumesOnBothSides()
    {
        var mixer = new SoundMixer(2);
        mixer.Play(0, Clip(1000, 1000), 0.5f, loops: false);
        mixer.Play(1, Clip(2000), 1, loops: false);

        Assert.That(Render(mixer, 3), Is.EqualTo(new short[] { 2500, 2500, 500, 500, 0, 0 }).Within(3));
        Assert.That((mixer.IsPlaying(0), mixer.IsPlaying(1)), Is.EqualTo((false, false)));
    }

    [Test]
    public void MusicGoesRoundUntilItIsStopped()
    {
        var mixer = new SoundMixer(1);
        mixer.Play(0, Clip(100, 200, 300), 1, loops: true);

        Assert.That(Render(mixer, 7).Where((_, index) => index % 2 == 0), Is.EqualTo(new short[] { 100, 200, 300, 100, 200, 300, 100 }).Within(1));
        mixer.Stop(0);
        Assert.That(Render(mixer, 2), Is.All.Zero);
    }

    [Test]
    public void TooMuchAtOnceIsCutOffAndDoesNotWrapAround()
    {
        var mixer = new SoundMixer(2);
        mixer.Play(0, Clip(30_000), 1, loops: false);
        mixer.Play(1, Clip(30_000), 1, loops: false);

        Assert.That(Render(mixer, 1)[0], Is.EqualTo(short.MaxValue));
    }

    [Test]
    public void AnEffectThatIsDecodedTooLateIsLeftOutButMusicWaits()
    {
        var effect = new TaskCompletionSource<SoundClip?>();
        var music = new TaskCompletionSource<SoundClip?>();
        var mixer = new SoundMixer(2);
        mixer.Play(0, effect.Task, 1, loops: false);
        mixer.Play(1, music.Task, 1, loops: true);
        Render(mixer, SoundClip.Rate);

        effect.SetResult(Clip(5000).Result);
        music.SetResult(Clip(700).Result);

        Assert.That(Render(mixer, 1)[0], Is.EqualTo(700).Within(1));
    }

    [TestCase(22_050, 1)]
    [TestCase(48_000, 2)]
    public void OtherRatesAndChannelsKeepTheirLengthAndPitch(int rate, short channels)
    {
        var samples = Enumerable.Range(0, rate).SelectMany(index =>
            Enumerable.Repeat((short)(Math.Sin(index * 440 * Math.Tau / rate) * 10_000), channels)).ToArray();

        var clip = SoundClip.Decode(Wav(samples, rate, channels));
        var mixer = new SoundMixer(1);
        mixer.Play(0, Task.FromResult<SoundClip?>(clip), 1, loops: false);
        var left = Render(mixer, SoundClip.Rate).Where((_, index) => index % 2 == 0).ToArray();
        var crossings = left.Zip(left.Skip(1)).Count(pair => pair.First < 0 && pair.Second >= 0);

        Assert.Multiple(() =>
        {
            Assert.That(clip.Seconds, Is.EqualTo(1).Within(0.001));
            Assert.That(crossings, Is.EqualTo(440).Within(1));
        });
    }

    [TestCase("a440.ogg")]
    [TestCase("a440.mp3")]
    public void CompressedSoundIsReadToo(string file)
    {
        var clip = SoundClip.Decode(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", file)));
        var mixer = new SoundMixer(1);
        mixer.Play(0, Task.FromResult<SoundClip?>(clip), 1, loops: false);
        var left = Render(mixer, (int)(clip.Seconds * SoundClip.Rate)).Where((_, index) => index % 2 == 0).ToArray();

        // Encoders add a little before and after, so the pitch is taken from the middle.
        var middle = left.AsSpan(SoundClip.Rate / 10, SoundClip.Rate * 3 / 10).ToArray();
        Assert.Multiple(() =>
        {
            Assert.That(clip.Seconds, Is.EqualTo(0.5).Within(0.1));
            Assert.That(middle.Zip(middle.Skip(1)).Count(pair => pair.First < 0 && pair.Second >= 0), Is.EqualTo(132).Within(1), "0.3 s of 440 Hz");
        });
    }

    [Test]
    public void AFileThatIsNoSoundIsRefusedAndNotPlayed()
    {
        Assert.That(() => SoundClip.Decode("RIFF____WAVEjunk"u8.ToArray()), Throws.TypeOf<InvalidDataException>());
    }
}

// Through the real SDL, with its driver that writes what a loudspeaker would get into a file.
[NonParallelizable]
[Platform(Exclude = "Win", Reason = "Sets the driver through the C library, which Windows keeps apart.")]
public class SdlAudioBackendTests
{
    // .NET keeps its own copy of the environment, which SDL does not see.
    [DllImport("libc")]
    private static extern int setenv(string name, string value, int overwrite);

    [DllImport("libc")]
    private static extern int unsetenv(string name);

    private string _folder = null!;

    [SetUp]
    public void MakeSounds()
    {
        _folder = Directory.CreateTempSubdirectory("ge-sound-").FullName;
        File.WriteAllBytes(Path.Combine(_folder, "beep.wav"), SoundMixerTests.Tone(1000, 0.3));
        setenv("SDL_AUDIODRIVER", "disk", 1);
        setenv("SDL_DISKAUDIOFILE", Path.Combine(_folder, "out.raw"), 1);
    }

    [TearDown]
    public void Clean()
    {
        unsetenv("SDL_AUDIODRIVER");
        Directory.Delete(_folder, recursive: true);
    }

    [Test]
    public void ASoundReachesTheDeviceAndEnds()
    {
        using (var backend = new SdlAudioBackend(_folder))
        {
            Assert.That(backend.IsAvailable, Is.True, backend.UnavailableReason);
            Assert.That(backend.TryPlay(3, "Beep", "beep.wav", SoundType.SoundEffect, 1, 0), Is.True);
            Assert.That(backend.IsPlaying(3), Is.True);
            Assert.That(() => backend.IsPlaying(3), Is.False.After(5000, 20));
        }

        var bytes = File.ReadAllBytes(Path.Combine(_folder, "out.raw"));
        var left = Enumerable.Range(0, bytes.Length / 4).Select(frame => BitConverter.ToInt16(bytes, frame * 4)).ToArray();
        Assert.Multiple(() =>
        {
            Assert.That(left.Max(), Is.GreaterThan(19_000));
            Assert.That(left.Zip(left.Skip(1)).Count(pair => pair.First < 0 && pair.Second >= 0), Is.EqualTo(300).Within(3), "0.3 s of 1000 Hz");
        });
    }

    [Test]
    public void AMissingFileIsSilentAndExplained()
    {
        using var backend = new SdlAudioBackend(_folder);

        backend.TryPlay(1, "Gone", "gone.wav", SoundType.SoundEffect, 1, 0);

        Assert.That(() => backend.UnavailableReason, Does.Contain("gone.wav cannot be played").After(3000, 20));
        Assert.That(backend.IsAvailable, Is.True, "one bad file does not take the others with it");
    }

    [Test]
    public void ManyEnginesCanComeAndGo()
    {
        for (var turn = 0; turn < 5; turn++)
        {
            using var backend = new SdlAudioBackend(_folder);
            Assert.That(backend.TryPlay(1, "Beep", "beep.wav", SoundType.BGM, 1, 0), Is.True);
        }
    }
}
