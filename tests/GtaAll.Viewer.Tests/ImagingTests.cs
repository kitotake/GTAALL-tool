using GtaAll.Core.Media;
using GtaAll.Imaging;
using static T;

static class ImagingTests
{
    public static void Run()
    {
        // --- décodage de toutes les images de référence (pixels attendus produits par un outil indépendant) ---
        foreach (var (name, exp) in M.images)
        {
            if (name.StartsWith("dds_dxt")) continue;   // compressés : comparés avec tolérance plus bas
            var ext = Path.GetExtension(name);
            try
            {
                var dec = ImageDecoding.Decode(Bytes(name), ext);
                Check(dec.Image.Width == exp.w && dec.Image.Height == exp.h && Sha1(dec.Image.Rgba) == exp.sha1, $"image de référence {name} : {exp.w}×{exp.h}, pixels identiques");
            }
            catch (Exception ex) { Check(false, $"image de référence {name} : exception {ex.GetType().Name} {ex.Message}"); }
        }

        // --- DXT1/3/5 : tolérance (arrondis du décodeur de référence différents) ---
        foreach (var name in M.images.Keys.Where(n => n.StartsWith("dds_dxt")))
        {
            var exp = Bytes(name + ".exp.rgba");
            var dec = ImageDecoding.Decode(Bytes(name), ".dds");
            int maxDiff = 0; long sum = 0;
            for (int i = 0; i < exp.Length; i++) { int d = Math.Abs(exp[i] - dec.Image.Rgba[i]); maxDiff = Math.Max(maxDiff, d); sum += d; }
            double mean = (double)sum / exp.Length;
            Check(dec.Image.Rgba.Length == exp.Length && maxDiff <= 8 && mean < 0.8, $"DDS compressé {name} : proche du décodeur de référence (écart max {maxDiff}, moyen {mean:0.00})");
        }

        // --- bloc BC2 : alpha explicite sur 4 bits ---
        {
            var blk = new byte[16];
            for (int i = 0; i < 8; i++) blk[i] = (byte)((2 * i) | ((2 * i + 1) << 4));   // alpha pixel k = k (quartet)
            blk[8] = 0x00; blk[9] = 0xF8; blk[10] = 0x1F; blk[11] = 0x00;                  // c0 rouge (F800), c1 bleu (001F)
            // indices : tous 0 -> couleur c0
            var o = new byte[64]; BcDecoder.DecodeBlock(BcDecoder.Format.Bc2, blk, o);
            bool ok = true;
            for (int k = 0; k < 16; k++) ok &= o[k * 4] == 255 && o[k * 4 + 1] == 0 && o[k * 4 + 2] == 0 && o[k * 4 + 3] == k * 17;
            Check(ok, "BC2 : couleur BC1 en 4 couleurs + alpha explicite 4 bits (k × 17)");
        }

        // --- encodeurs : aller-retour exact ---
        {
            var rnd = new Random(7); int w = 17, h = 11; var px = new byte[w * h * 4]; rnd.NextBytes(px);
            var img = new RasterImage(w, h, px);
            foreach (var fmt in new[] { "png", "bmp", "tga" })
            {
                var back = ImageDecoding.Decode(ImageDecoding.Encode(img, fmt), "." + fmt).Image;
                Check(back.Width == w && back.Height == h && back.Rgba.AsSpan().SequenceEqual(px), $"aller-retour {fmt.ToUpper()} avec alpha : pixels identiques");
            }
            var opaque = (byte[])px.Clone(); for (int i = 3; i < opaque.Length; i += 4) opaque[i] = 255;
            var bo = ImageDecoding.Decode(ImageDecoding.Encode(new RasterImage(w, h, opaque), "bmp"), ".bmp").Image;
            Check(bo.Rgba.AsSpan().SequenceEqual(opaque), "aller-retour BMP 24 bits (sans alpha) : pixels identiques");
            Check(w * 3 % 4 != 0, "(contrôle) la largeur de test impose un remplissage de ligne BMP");
        }

        // --- canaux ---
        {
            var img = new RasterImage(2, 1, new byte[] { 10, 20, 30, 40, 50, 60, 70, 80 });
            Check(ImageChannels.Apply(img, ChannelMode.Normal) == img, "canaux : Normal renvoie l'image elle-même");
            Check(ImageChannels.Apply(img, ChannelMode.Red).Rgba.SequenceEqual(new byte[] { 10, 10, 10, 255, 50, 50, 50, 255 }), "canaux : rouge isolé en gris");
            Check(ImageChannels.Apply(img, ChannelMode.Alpha).Rgba.SequenceEqual(new byte[] { 40, 40, 40, 255, 80, 80, 80, 255 }), "canaux : alpha isolé en gris opaque");
            Check(ImageChannels.Apply(img, ChannelMode.Opaque).Rgba.SequenceEqual(new byte[] { 10, 20, 30, 255, 50, 60, 70, 255 }), "canaux : alpha ignoré");
            Check(img.Rgba[3] == 40, "canaux : la source n'est pas modifiée");
        }

        // --- robustesse : données corrompues -> exception claire, jamais de plantage ni de grosse allocation ---
        {
            bool Throws<TEx>(Action a) where TEx : Exception { try { a(); return false; } catch (TEx) { return true; } }
            var png = Bytes("png_rgba8.png");
            Check(Throws<InvalidDataException>(() => ImageDecoding.Decode(png.AsSpan(0, 40).ToArray(), ".png")), "PNG tronqué : InvalidDataException");
            Check(Throws<InvalidDataException>(() => ImageDecoding.Decode(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12 }, ".png")), "signature inconnue : InvalidDataException");
            var huge = (byte[])png.Clone(); huge[16] = 0x7F; huge[17] = 0xFF; huge[18] = 0xFF; huge[19] = 0xFF;   // largeur 2 milliards
            Check(Throws<InvalidDataException>(() => ImageDecoding.Decode(huge, ".png")) || Throws<NotSupportedException>(() => ImageDecoding.Decode(huge, ".png")), "PNG à dimensions démesurées : refusé avant allocation");
            var dds = Bytes("dds_argb8.dds");
            Check(Throws<InvalidDataException>(() => ImageDecoding.Decode(dds.AsSpan(0, 100).ToArray(), ".dds")), "DDS tronqué (en-tête) : InvalidDataException");
            var trunc = ImageDecoding.Decode(dds.AsSpan(0, dds.Length - 40).ToArray(), ".dds");
            Check(trunc.Image.Width == 9, "DDS dont les données sont tronquées : décodé partiellement, sans exception");
            var bad = (byte[])Bytes("dds_dxt1.dds").Clone(); bad[12] = 0xFF; bad[13] = 0xFF; bad[14] = 0xFF; bad[15] = 0x7F;
            Check(Throws<InvalidDataException>(() => ImageDecoding.Decode(bad, ".dds")), "DDS à hauteur démesurée : refusé");
            var rnd = new Random(3); int survived = 0, total = 0;
            foreach (var n in new[] { "png_rgb8.png", "png_pal4_adam7.png", "bmp_rgb24.bmp", "tga_rle.tga", "dds_dxt5.dds", "dds_r5g6b5.dds" })
                for (int k = 0; k < 40; k++)
                {
                    var b = Bytes(n); for (int j = 0; j < 6; j++) b[rnd.Next(b.Length)] = (byte)rnd.Next(256);
                    total++;
                    try { ImageDecoding.Decode(b, Path.GetExtension(n)); survived++; }
                    catch (InvalidDataException) { survived++; } catch (NotSupportedException) { survived++; } catch (EndOfStreamException) { survived++; }
                    catch (Exception ex) { Console.WriteLine($"   exception inattendue sur {n} : {ex.GetType().Name} {ex.Message}"); }
                }
            Check(survived == total, $"fuzz : {total} fichiers corrompus, uniquement des erreurs prévues ({survived}/{total})");
        }

        // --- DDS : informations ---
        {
            var i = DdsReader.ReadInfo(Bytes("dds_dxt5.dds"));
            Check(i.Width == 32 && i.Height == 20 && i.FormatName.Contains("BC3") && i.Decodable, "DDS : informations (dimensions, format BC3)");
            var i2 = DdsReader.ReadInfo(Bytes("dds_rgba8_dx10.dds"));
            Check(i2.HasDx10Header && i2.FormatName == "RGBA8", "DDS : en-tête DX10 reconnu");
        }
    }
}
