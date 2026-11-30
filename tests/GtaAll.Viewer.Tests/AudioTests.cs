using GtaAll.Audio.Codecs;
using GtaAll.Core.Media;
using static T;

static class AudioTests
{
    public static void Run()
    {
        foreach (var (name, exp) in M.audio)
        {
            try
            {
                var dec = AudioDecoder.Decode(Bytes(name));
                var refPcm = Shorts(Bytes(exp.@ref!));
                var a = dec.Audio;
                bool shape = a.SampleRate == exp.sr && a.Channels == exp.ch;
                int frameDiff = Math.Abs(a.FrameCount - exp.frames);
                // écart avec le décodage de référence (libsndfile / libvorbis / libopus)
                int n = Math.Min(a.Samples.Length, refPcm.Length);
                int maxDiff = 0; double err = 0, sig = 0;
                for (int i = 0; i < n; i++) { int d = a.Samples[i] - refPcm[i]; maxDiff = Math.Max(maxDiff, Math.Abs(d)); err += (double)d * d; sig += (double)refPcm[i] * refPcm[i]; }
                double rel = sig > 0 ? Math.Sqrt(err / sig) : 0;
                bool lossy = name.EndsWith(".ogg") || name.EndsWith(".opus");
                bool ok = shape && (lossy ? frameDiff <= 1 && rel < 0.02 : frameDiff == 0 && maxDiff <= 2);
                Check(ok, $"audio {name} : {a.SampleRate} Hz, {a.Channels} canal(aux), {a.FrameCount}/{exp.frames} trames, écart max {maxDiff}, relatif {rel:0.0000}");
            }
            catch (Exception ex) { Check(false, $"audio {name} : exception {ex.GetType().Name} : {ex.Message}"); }
        }

        // formats : noms et propriétés
        var v = AudioDecoder.Decode(Bytes("ogg_vorbis_stereo.ogg"));
        Check(v.Format == "Ogg Vorbis" && v.Properties.Any(p => p.Name == "Durée"), "Vorbis : format et propriétés");
        var o = AudioDecoder.Decode(Bytes("opus_stereo.opus"));
        Check(o.Format == "Opus" && o.Audio.SampleRate == 48000, "Opus : décodé à 48 kHz");
        Check(Math.Abs(o.Audio.Duration.TotalSeconds - 0.5) < 0.01, "Opus : durée exacte après retrait du pré-roulement et du remplissage");

        // forme d'onde
        var tone = AudioDecoder.Decode(Bytes("wav_pcm16_mono.wav")).Audio;
        var peaks = tone.Peaks(100);
        Check(peaks.Length == 200 && peaks.Max() > 0.4f && peaks.Max() <= 0.51f && peaks.Min() < -0.4f, "forme d'onde : 100 paires (min, max) cohérentes avec une sinusoïde d'amplitude 0,5");

        // aller-retour WAV
        using var ms = new MemoryStream();
        WavCodec.Write(tone, ms);
        var back = WavCodec.Decode(ms.ToArray(), 1 << 28, out var info);
        Check(back.Samples.AsSpan().SequenceEqual(tone.Samples) && info.FormatTag == 1 && info.BitsPerSample == 16, "écriture WAV : relecture identique");
        var viaSf = ms.ToArray();
        Check(viaSf.AsSpan(0, 4).SequenceEqual("RIFF"u8) && BitConverter.ToUInt32(viaSf, 4) == viaSf.Length - 8, "écriture WAV : en-tête RIFF cohérent");

        // robustesse
        bool Throws(Func<object> f) { try { f(); return false; } catch (InvalidDataException) { return true; } catch (NotSupportedException) { return true; } }
        var wav = Bytes("wav_pcm16_mono.wav");
        Check(Throws(() => AudioDecoder.Decode(wav.AsSpan(0, 20).ToArray())), "WAV tronqué avant « data » : erreur claire");
        var stream = (byte[])wav.Clone(); stream[40] = stream[41] = stream[42] = stream[43] = 0;   // taille « data » = 0 (WAV en flux)
        Check(AudioDecoder.Decode(stream).Audio.FrameCount == 4410, "WAV à taille « data » nulle (flux) : lit jusqu'à la fin du fichier");
        var cut = wav.AsSpan(0, wav.Length - 1001).ToArray();
        Check(AudioDecoder.Decode(cut).Audio.FrameCount == (wav.Length - 1001 - 44) / 2, "WAV tronqué dans les données : décodé jusqu'au bout des données présentes");
        Check(Throws(() => AudioDecoder.Decode(new byte[100])), "format inconnu : erreur claire");
        var rnd = new Random(5); int survived = 0, total = 0;
        foreach (var nme in new[] { "ogg_vorbis_mono.ogg", "opus_mono.opus", "wav_float32.wav" })
            for (int k = 0; k < 25; k++)
            {
                var b = Bytes(nme); for (int j = 0; j < 8; j++) b[rnd.Next(b.Length)] = (byte)rnd.Next(256);
                total++;
                try { AudioDecoder.Decode(b); survived++; }
                catch (InvalidDataException) { survived++; } catch (NotSupportedException) { survived++; } catch (EndOfStreamException) { survived++; }
                catch (Exception ex) { Console.WriteLine($"   exception inattendue sur {nme} : {ex.GetType().Name} {ex.Message}"); }
            }
        Check(survived == total, $"fuzz audio : {total} fichiers corrompus, uniquement des erreurs prévues ({survived}/{total})");
    }
}
