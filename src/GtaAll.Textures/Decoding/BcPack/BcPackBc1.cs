// Portage C# du décodeur de référence Python de bcpack-rs (python/bcpack.py).
// bcpack-rs, Ahmet Dedeler (https://github.com/Ahmet-Dedeler/bcpack-rs), licence MIT OR Apache-2.0 : en-tête et crédit conservés.
// Couche entropique : port, cycle par cycle, du décodeur rANS de Microsoft silicon-rans (mdu_minirans.v, MIT, © Microsoft Corporation).
//
// EXACTITUDE : la couche entropique (rANS) est exacte ; la couche « blocs » repose sur deux petites tables ajustées statistiquement
// (fenêtre d'extrémités, codebook d'indices). Le rendu est donc APPROCHÉ (PSNR médian ≈ 35 dB d'après bcpack-rs), pas bit à bit.
namespace GtaAll.Textures.Decoding.BcPack;

/// <summary>Erreur de décodage d'un bloc BCPack (flux tronqué, corrompu, ou qui n'est pas un flux BC1 unique).</summary>
public sealed class BcPackException : Exception
{
    public BcPackException(string message) : base(message) { }
}

/// <summary>Décodeur BCPack BC1 (codec 0x04) : flux BCPack → blocs BC1 standards (8 octets par bloc, ordre Gfx10 inchangé).</summary>
public static class BcPackBc1
{
    private const uint L = 1u << 24;
    private const int FeedWindow = 8;
    private const int LaneCount = 12;
    private const int MaxBlocks = 1 << 20;

    // largeur de symbole − 1 des 12 voies BC1 : 0 = copie de bloc, 1 = constante, 2-7 = R0 G0 B0 R1 G1 B1, 8-11 = quadrants d'indices
    private static readonly int[] AlphabetBits = { 7, 7, 4, 5, 4, 4, 5, 4, 7, 7, 7, 7 };
    private static readonly int[] EndpointWidths = { 5, 6, 5, 5, 6, 5 };

    private enum St { Idle, Hdr0, Hdr1, Hdr2, Proc, Drain }

    private sealed class Lane
    {
        public int Idx, Ab, Target;
        public St State = St.Idle;
        public int Ib;
        public bool IbFull;
        public int Sym;
        public bool SymFull;
        public int InRem, OutRem;
        public uint P0, P1;
        public bool Hdr3, Flush;
        public int Q, Eab;
        public bool Done, Go = true, Stall;
        public ushort[] Syms = Array.Empty<ushort>();
        public int SymCount;
        public uint Final;
        public int ModelBase;   // (eab * 16 + q) * 10

        public bool NeedByte()
        {
            if (IbFull) return false;
            if (State is St.Hdr0 or St.Hdr1 or St.Hdr2) return true;
            return State == St.Proc && InRem > 0;
        }
    }

    // ---- modèle rANS (mdu_minirans.v) ----

    private static int Inverse(int modelBase, int eab, int cf)
    {
        int nseg = eab + 2;
        int seg = 0;
        for (int k = nseg - 1; k >= 1; k--)
        {
            if (cf >= BcPackTables.Base[modelBase + k]) { seg = k; break; }
        }
        int baseX = seg == 0 ? 0 : 1 << (seg - 1);
        uint dist = (uint)((cf - BcPackTables.Base[modelBase + seg]) + BcPackTables.Rn[modelBase + seg]) & 0xFFFFu;
        ulong prod = (ulong)dist * BcPackTables.Rf[modelBase + seg];
        uint steps = (uint)(((prod & 0xFFFFFFFFUL) >> 15) >> BcPackTables.Rs[modelBase + seg]) & 0x1FFu;
        return (baseX + (int)steps) & 0x1FF;
    }

    private static uint ForwardState(Lane ln, uint x, int sym)
    {
        int mb = ln.ModelBase;
        int seg = sym == 0 ? 0 : 32 - System.Numerics.BitOperations.LeadingZeroCount((uint)sym);   // longueur en bits
        int st = seg == 0 ? 0 : 1 << (seg - 1);
        int fa = BcPackTables.Freq[mb + seg];
        int cfa = (BcPackTables.Base[mb + seg] + fa * (sym - st)) & 0xFFFF;
        int f, cf;
        if (cfa == 0) { f = (fa - 1) & 0xFFFF; cf = 1; }
        else { f = fa; cf = cfa; }
        long v = (long)f * (x >> 16) + (x & 0xFFFF) - cf;
        return (uint)(v & 0xFFFFFFFFL);
    }

    // ---- décodeur multi-voies ----

    /// <summary>Exécute les 12 voies sur un flux d'octets partagé. Retourne les symboles de chaque voie et le nombre d'octets consommés.</summary>
    public static ushort[][] DecodeSymbols(ReadOnlySpan<byte> data, int blocks, out int consumed)
    {
        if (blocks <= 0 || blocks > MaxBlocks) throw new BcPackException($"nombre de blocs {blocks} hors limites");
        var lanes = new Lane[LaneCount];
        for (int i = 0; i < LaneCount; i++)
            lanes[i] = new Lane { Idx = i, Ab = AlphabetBits[i], Target = blocks, Syms = new ushort[blocks] };
        var slots = new bool[LaneCount];
        int pos = 0, end = data.Length;
        long cycle = 0;
        long maxCycles = 64L * ((long)blocks * LaneCount + data.Length) + 1000;
        long lastChange = 0;
        long lastPos = -1, lastSyms = -1, lastStates = -1;

        while (cycle < maxCycles)
        {
            // phase 0 : mise à jour avant, alimentation en octets (ordre des voies, au plus FeedWindow par cycle), remise des symboles
            int served = 0;
            for (int li = 0; li < LaneCount; li++)
            {
                var ln = lanes[li];
                bool symReady = !slots[ln.Idx];
                bool blockedOut = ln.SymFull && !symReady;
                bool need = ln.NeedByte();
                bool req = need && !blockedOut;
                bool valid = false;
                int b = 0;
                if (req && served < FeedWindow && pos < end) { b = data[pos]; valid = true; }
                ln.Stall = (need && !valid) || blockedOut;
                if (ln.Stall) continue;
                if (ln.State is St.Proc or St.Drain) ln.P0 = ln.SymFull ? ForwardState(ln, ln.P1, ln.Sym) : ln.P1;
                if (valid) { ln.Ib = b; pos++; served++; ln.IbFull = true; }
                if (ln.SymFull)
                {
                    slots[ln.Idx] = true;
                    if (ln.SymCount < ln.Syms.Length) ln.Syms[ln.SymCount] = (ushort)ln.Sym;
                    ln.SymCount++;
                    ln.SymFull = false;
                }
            }

            // phase 1 : automate d'en-tête, renormalisation, décodage de symbole
            for (int li = 0; li < LaneCount; li++)
            {
                var ln = lanes[li];
                if (ln.Stall) continue;
                St st = ln.State;
                switch (st)
                {
                    case St.Idle:
                        if (ln.Go)
                        {
                            ln.Go = false;
                            ln.State = St.Hdr0;
                            ln.OutRem = ln.Target;
                            ln.P0 = ln.P1 = 0;
                        }
                        break;
                    case St.Hdr0:
                        if (ln.IbFull)
                        {
                            int b = ln.Ib;
                            ln.IbFull = false;
                            ln.InRem = 0;
                            ln.State = St.Hdr1;
                            ln.Q = b & 15;
                            ln.Hdr3 = (b & 0x20) != 0;
                            ln.Flush = (b & 0x10) != 0;
                            int e = ln.Ab - (b >> 6);
                            if (e < 0) e &= 15;
                            ln.Eab = e < 10 ? e : 9;
                            if (ln.Eab > 8) throw new BcPackException($"voie {ln.Idx} : l'en-tête choisit l'alphabet {ln.Eab}");
                            ln.ModelBase = (ln.Eab * 16 + ln.Q) * 10;
                        }
                        break;
                    case St.Hdr1:
                        if (ln.IbFull)
                        {
                            ln.IbFull = false;
                            if (ln.Hdr3) { ln.InRem = ln.Ib; ln.State = St.Hdr2; }
                            else { ln.InRem = ln.Ib + 1; ln.State = St.Proc; }
                        }
                        break;
                    case St.Hdr2:
                        if (ln.IbFull)
                        {
                            ln.IbFull = false;
                            ln.InRem = ((ln.Ib << 8) | (ln.InRem & 0xFF)) + 257;
                            ln.State = St.Proc;
                        }
                        break;
                    default:   // Proc ou Drain
                    {
                        bool will = st == St.Proc && ln.P0 < L && ln.InRem > 0 && ln.IbFull;
                        uint x = will ? (((ln.P0 & 0xFFFFFFu) << 8) | (uint)ln.Ib) : ln.P0;
                        bool nsf = x > L && ln.OutRem > 0;
                        int newOut = nsf ? ln.OutRem - 1 : ln.OutRem;
                        ln.P1 = x;
                        ln.OutRem = newOut;
                        if (nsf) ln.Sym = Inverse(ln.ModelBase, ln.Eab, (int)(x & 0xFFFF));
                        ln.SymFull = nsf;
                        if (st == St.Proc)
                        {
                            if (will) { ln.InRem--; ln.IbFull = false; }
                            if (ln.InRem == 0)
                            {
                                if (newOut > 0)
                                {
                                    if (x == L) { ln.State = St.Hdr0; if (ln.Flush) ln.P1 = 0; }
                                    else ln.State = St.Drain;
                                }
                                else
                                {
                                    ln.Done = true;
                                    ln.State = St.Idle;
                                    ln.Final = nsf ? ForwardState(ln, x, ln.Sym) : x;
                                }
                            }
                        }
                        else if (x <= L)
                        {
                            if (newOut > 0)
                            {
                                ln.State = St.Hdr0;
                                if (ln.Flush) { ln.P0 = 0; ln.P1 = 0; }
                            }
                            else
                            {
                                ln.Done = true;
                                ln.State = St.Idle;
                                ln.Final = nsf ? ForwardState(ln, x, ln.Sym) : x;
                            }
                        }
                        break;
                    }
                }
            }

            // vecteur de symboles en pas de loup : libéré quand toutes les voies encore actives ont un symbole
            bool anySlot = false, allActive = true;
            for (int i = 0; i < LaneCount; i++)
            {
                if (slots[i]) anySlot = true;
                bool inactive = lanes[i].Done && !lanes[i].SymFull && !slots[i];
                if (!inactive && !slots[i]) allActive = false;
            }
            if (anySlot && allActive) Array.Clear(slots);
            cycle++;

            bool allDone = true;
            for (int i = 0; i < LaneCount; i++) if (!(lanes[i].Done && !lanes[i].SymFull)) { allDone = false; break; }
            if (allDone)
            {
                for (int i = 0; i < LaneCount; i++)
                {
                    uint f = lanes[i].Final;
                    if (f != L && f != (L >> 8) && f != (L >> 16))
                        throw new BcPackException($"la voie {i} se termine dans un état illégal");
                    if (lanes[i].SymCount != blocks)
                        throw new BcPackException($"la voie {i} a produit {lanes[i].SymCount} symboles au lieu de {blocks}");
                }
                consumed = pos;
                var res = new ushort[LaneCount][];
                for (int i = 0; i < LaneCount; i++) res[i] = lanes[i].Syms;
                return res;
            }

            long symsTotal = 0, statesTotal = 0;
            for (int i = 0; i < LaneCount; i++) { symsTotal += lanes[i].SymCount; statesTotal += (int)lanes[i].State; }
            if (pos != lastPos || symsTotal != lastSyms || statesTotal != lastStates)
            {
                lastPos = pos; lastSyms = symsTotal; lastStates = statesTotal; lastChange = cycle;
            }
            else if (cycle - lastChange > 64)
                throw new BcPackException($"aucune progression (flux tronqué ou ce n'est pas du BCPack BC1) à l'octet {pos}");
        }
        throw new BcPackException("limite de cycles atteinte");
    }

    // ---- sémantique BC1 ----

    private static int UnZigZag(int v) => (v & 1) != 0 ? -((v + 1) >> 1) : v >> 1;

    private static readonly int[] QuadOx = { 0, 2, 0, 2 };
    private static readonly int[] QuadOy = { 0, 0, 2, 2 };
    private static readonly int[] GroupDx = { 0, 1, 0, 1 };
    private static readonly int[] GroupDy = { 0, 0, 1, 1 };

    // les codes d'indice BC1 0, 2, 3, 1 sont les positions 0, 1, 2, 3 le long de la ligne d'endpoints (bcpack-rs PR #11)
    private static readonly int[] CodeToPos = { 0, 3, 1, 2 };
    private static readonly int[] PosToCode = { 0, 2, 3, 1 };

    private static uint[][] QuadMasks(byte[] quads)
    {
        var masks = new uint[4][];
        for (int q = 0; q < 4; q++)
        {
            masks[q] = new uint[256];
            for (int s = 0; s < 256; s++)
            {
                uint w = 0;
                for (int k = 0; k < 4; k++)
                {
                    int x = QuadOx[q] + GroupDx[k], y = QuadOy[q] + GroupDy[k];
                    w |= (uint)quads[s * 4 + k] << (2 * (4 * y + x));
                }
                masks[q][s] = w;
            }
        }
        return masks;
    }

    private static readonly uint[][] DefaultMasks = QuadMasks(BcPackTables.Bc1Quads);

    /// <summary>
    /// Ajoute, pixel par pixel, le résidu d'indice <paramref name="residual"/> à l'indice du bloc de référence <paramref name="reference"/>, modulo 4,
    /// le long de la ligne d'endpoints (codes 0, 2, 3, 1 = positions 0, 1, 2, 3). Un résidu « tout code 0 » laisse la référence inchangée.
    /// </summary>
    public static uint AddIndexLines(uint reference, uint residual)
    {
        uint o = 0;
        for (int p = 0; p < 16; p++)
        {
            int pos = (CodeToPos[(int)((reference >> (2 * p)) & 3)] + CodeToPos[(int)((residual >> (2 * p)) & 3)]) & 3;
            o |= (uint)PosToCode[pos] << (2 * p);
        }
        return o;
    }

    /// <summary>
    /// Assemble les blocs BC1 à partir des symboles des 12 voies. <paramref name="window"/> : 256 × 6 valeurs ; <paramref name="fitted"/> : 256 indicateurs
    /// (null = tous fiables). <paramref name="unreliable"/> : nombre de blocs dont une chaîne de références atteint un emplacement non ajusté ou une référence
    /// d'indice située avant le début du bloc (sans table connue).
    /// <paramref name="indexReference"/> : vrai (défaut) = la voie 1 est la référence d'indice x (blocs en arrière, 0 = aucune) et la référence d'endpoints vaut
    /// x + unzigzag(voie 0) modulo 256 (bcpack-rs PR #11) ; faux = ancien comportement qui ignore la voie 1 (conservé pour les vecteurs de test antérieurs).
    /// </summary>
    public static byte[] Assemble(ushort[][] syms, byte[] window, byte[]? fitted, byte[]? quads, out int unreliable, bool indexReference = true)
    {
        int n = syms[0].Length;
        var masks = quads == null ? DefaultMasks : QuadMasks(quads);
        var e = new int[n * 6];
        var words = new uint[n];
        var tainted = new bool[n];
        int bad = 0;
        var output = new byte[n * 8];
        for (int i = 0; i < n; i++)
        {
            int x = indexReference ? syms[1][i] & 255 : 0;
            int d = (x + UnZigZag(syms[0][i])) & 255;
            for (int k = 0; k < 6; k++)
            {
                int p;
                if (d == 0) p = 0;
                else if (d <= i) p = e[(i - d) * 6 + k];
                else p = window[((i - d) & 255) * 6 + k];
                int mod = 1 << EndpointWidths[k];
                e[i * 6 + k] = (p + UnZigZag(syms[2 + k][i])) & (mod - 1);
            }
            bool t;
            if (d == 0) t = false;
            else if (d <= i) t = tainted[i - d];
            else t = fitted != null && fitted[(i - d) & 255] == 0;

            uint res = masks[0][syms[8][i] & 255] | masks[1][syms[9][i] & 255] | masks[2][syms[10][i] & 255] | masks[3][syms[11][i] & 255];
            uint word = res;
            if (x != 0)
            {
                if (x <= i) { word = AddIndexLines(words[i - x], res); t |= tainted[i - x]; }
                else { word = AddIndexLines(0, res); t = true; }   // référence d'indice avant le bloc 0 : table inconnue
            }
            words[i] = word;
            tainted[i] = t;
            if (t) bad++;

            int c0 = (e[i * 6] << 11) | (e[i * 6 + 1] << 5) | e[i * 6 + 2];
            int c1 = (e[i * 6 + 3] << 11) | (e[i * 6 + 4] << 5) | e[i * 6 + 5];
            int o = i * 8;
            output[o] = (byte)c0; output[o + 1] = (byte)(c0 >> 8);
            output[o + 2] = (byte)c1; output[o + 3] = (byte)(c1 >> 8);
            output[o + 4] = (byte)word; output[o + 5] = (byte)(word >> 8); output[o + 6] = (byte)(word >> 16); output[o + 7] = (byte)(word >> 24);
        }
        unreliable = bad;
        return output;
    }

    /// <summary><see cref="Assemble"/> avec les tables intégrées (fenêtre d'endpoints et codebook d'indices ajustés).</summary>
    public static byte[] AssembleBuiltIn(ushort[][] syms, out int unreliable, bool indexReference = true)
        => Assemble(syms, BcPackTables.Bc1Window, BcPackTables.Bc1WindowFitted, null, out unreliable, indexReference);

    /// <summary>
    /// Décode un flux BCPack BC1 de <paramref name="blocks"/> blocs avec les tables intégrées. Lève <see cref="BcPackException"/> si le flux n'est pas
    /// un flux BC1 unique et valide, ou si un bloc dépend d'un emplacement de fenêtre non ajusté ou d'une référence d'indice avant le bloc 0 (jamais d'image fausse en silence).
    /// </summary>
    public static byte[] Decode(ReadOnlySpan<byte> chunk, int blocks) => Decode(chunk, blocks, BcPackBc1Tables.BuiltIn);

    /// <summary>Comme <see cref="Decode(ReadOnlySpan{byte}, int)"/> avec un jeu de tables explicite (par exemple des tables plus récentes chargées depuis des fichiers JSON).</summary>
    public static byte[] Decode(ReadOnlySpan<byte> chunk, int blocks, BcPackBc1Tables tables)
    {
        var syms = DecodeSymbols(chunk, blocks, out int consumed);
        for (int i = consumed; i < chunk.Length; i++)
            if (chunk[i] != 0) throw new BcPackException($"octets non nuls après la fin du flux ({consumed} sur {chunk.Length} consommés)");
        var data = Assemble(syms, tables.Window, tables.Fitted, ReferenceEquals(tables, BcPackBc1Tables.BuiltIn) ? null : tables.Quads, out int unreliable);
        if (unreliable > 0) throw new BcPackException($"{unreliable} bloc(s) dépendent d'un emplacement de fenêtre non ajusté ou d'une référence d'indice avant le bloc 0 : décodage refusé");
        return data;
    }
}
