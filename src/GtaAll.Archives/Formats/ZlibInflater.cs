using System.Buffers.Binary;
using System.Runtime.CompilerServices;

namespace GtaAll.Core.Formats;

/// <summary>
/// Décompresseur zlib/deflate écrit pour GTAALL-tool (algorithme classique "puff").
/// Contrairement à ZLibStream, il indique combien d'octets le flux occupe, ce qui est
/// nécessaire pour enchaîner les flux zlib d'une archive RPF9.
/// </summary>
public static class ZlibInflater
{
    /// <summary>Résultat d'une tentative de décompression : un flux invalide ne s'améliore pas avec plus de données, un flux tronqué si.</summary>
    public enum InflateStatus { Ok, Invalid, NeedMoreInput }

    /// <summary>Tente de décompresser un flux zlib commençant à <paramref name="start"/>.</summary>
    public static bool TryInflate(byte[] buf, int start, int end, int maxOut,
        out byte[] output, out int outLength, out int consumed)
        => Inflate(buf, start, end, maxOut, out output, out outLength, out consumed) == InflateStatus.Ok;

    /// <summary>
    /// Comme <see cref="TryInflate"/>, mais distingue un flux <b>invalide</b> d'un flux dont les données <b>s'arrêtent trop tôt</b> (fenêtre de lecture trop courte) :
    /// l'appelant peut ainsi n'agrandir sa fenêtre que dans le second cas.
    /// </summary>
    public static InflateStatus Inflate(byte[] buf, int start, int end, int maxOut,
        out byte[] output, out int outLength, out int consumed)
    {
        var buffer = new byte[1 << 16];
        var status = InflateInto(buf, start, end, maxOut, ref buffer, out outLength, out consumed);
        output = status == InflateStatus.Ok ? buffer : Array.Empty<byte>();
        return status;
    }

    /// <summary>
    /// Comme ci-dessus, mais décompresse dans un tampon de l'appelant, réutilisable d'un flux à l'autre (remplacé par un plus grand si besoin).
    /// Seuls les <paramref name="outLength"/> premiers octets ont un sens, et seulement si le résultat est <see cref="InflateStatus.Ok"/>.
    /// </summary>
    public static InflateStatus InflateInto(byte[] buf, int start, int end, int maxOut,
        ref byte[] buffer, out int outLength, out int consumed)
    {
        outLength = 0; consumed = 0;
        if (end - start < 6) return InflateStatus.NeedMoreInput;
        int cmf = buf[start], flg = buf[start + 1];
        if ((cmf & 0x0F) != 8 || ((cmf << 8) | flg) % 31 != 0 || (flg & 0x20) != 0) return InflateStatus.Invalid;
        try
        {
            var st = new State(buf, start + 2, end, maxOut, buffer);
            st.Run();
            st.Settle();
            int p = st.Pos;
            if (p + 4 > end) return InflateStatus.NeedMoreInput;
            uint expected = (uint)(buf[p] << 24 | buf[p + 1] << 16 | buf[p + 2] << 8 | buf[p + 3]);
            if (Adler32(st.Out, st.OutLen) != expected) return InflateStatus.Invalid;
            buffer = st.Out; outLength = st.OutLen; consumed = p + 4 - start;
            return InflateStatus.Ok;
        }
        catch (InflateException ex) { return ex.Truncated ? InflateStatus.NeedMoreInput : InflateStatus.Invalid; }
    }

    private static uint Adler32(byte[] d, int n)
    {
        uint a = 1, b = 0;
        int i = 0;
        while (i < n)
        {
            int chunk = Math.Min(5552, n - i);
            for (int k = 0; k < chunk; k++) { a += d[i + k]; b += a; }
            a %= 65521; b %= 65521; i += chunk;
        }
        return (b << 16) | a;
    }

    private sealed class InflateException : Exception { public bool Truncated { get; init; } }

    /// <summary>
    /// Code de Huffman canonique. <see cref="Count"/> et <see cref="Symbol"/> (construction classique) servent à vérifier le code ;
    /// <see cref="Table"/> en dérive une table de recherche indexée par les <c>MaxLen</c> prochains bits du flux (bit de poids faible d'abord) :
    /// entrée = (symbole &lt;&lt; 4) | longueur du code, 0 si aucun code ne correspond.
    /// </summary>
    private sealed class Huff
    {
        public readonly short[] Count = new short[16];
        public readonly short[] Symbol;
        public int[] Table = new int[1];
        public int Mask;

        public Huff(int n) { Symbol = new short[n]; }

        public int Build(short[] lengths, int off, int n)
        {
            Array.Clear(Count);
            for (int i = 0; i < n; i++) Count[lengths[off + i]]++;
            if (Count[0] == n) return 0;
            int left = 1;
            for (int len = 1; len < 16; len++)
            {
                left <<= 1; left -= Count[len];
                if (left < 0) return left;
            }
            var offs = new short[16];
            for (int len = 1; len < 15; len++) offs[len + 1] = (short)(offs[len] + Count[len]);
            for (int s = 0; s < n; s++)
                if (lengths[off + s] != 0) Symbol[offs[lengths[off + s]]++] = (short)s;
            return left;
        }

        /// <summary>À appeler après un <see cref="Build"/> accepté (code complet, ou incomplet toléré).</summary>
        public void BuildTable()
        {
            int maxLen = 0;
            for (int len = 1; len < 16; len++) if (Count[len] > 0) maxLen = len;
            int size = 1 << maxLen;
            if (Table.Length < size) Table = new int[Math.Max(size, 1 << 10)];
            Array.Clear(Table, 0, size);
            Mask = size - 1;
            int code = 0, idx = 0;
            for (int len = 1; len <= maxLen; len++)
            {
                for (int k = 0; k < Count[len]; k++, code++)
                {
                    int rev = 0;
                    for (int b = 0, c = code; b < len; b++, c >>= 1) rev = (rev << 1) | (c & 1);
                    int entry = (Symbol[idx++] << 4) | len;
                    for (int t = rev; t < size; t += 1 << len) Table[t] = entry;
                }
                code <<= 1;
            }
        }
    }

    private static readonly short[] LBase = { 3,4,5,6,7,8,9,10,11,13,15,17,19,23,27,31,35,43,51,59,67,83,99,115,131,163,195,227,258 };
    private static readonly short[] LExt = { 0,0,0,0,0,0,0,0,1,1,1,1,2,2,2,2,3,3,3,3,4,4,4,4,5,5,5,5,0 };
    private static readonly short[] DBase = { 1,2,3,4,5,7,9,13,17,25,33,49,65,97,129,193,257,385,513,769,1025,1537,2049,3073,4097,6145,8193,12289,16385,24577 };
    private static readonly short[] DExt = { 0,0,0,0,1,1,2,2,3,3,4,4,5,5,6,6,7,7,8,8,9,9,10,10,11,11,12,12,13,13 };
    private static readonly byte[] Order = { 16,17,18,0,8,7,9,6,10,5,11,4,12,3,13,2,14,1,15 };

    private static readonly Huff FixedLen = new(288), FixedDist = new(30);
    static ZlibInflater()
    {
        var l = new short[288];
        for (int i = 0; i < 144; i++) l[i] = 8;
        for (int i = 144; i < 256; i++) l[i] = 9;
        for (int i = 256; i < 280; i++) l[i] = 7;
        for (int i = 280; i < 288; i++) l[i] = 8;
        FixedLen.Build(l, 0, 288); FixedLen.BuildTable();
        var d = new short[30];
        Array.Fill(d, (short)5);
        FixedDist.Build(d, 0, 30); FixedDist.BuildTable();
    }

    /// <summary>Codes dynamiques réutilisés d'un appel à l'autre (une table de 32 Ki entrées par code ne doit pas être réallouée pour chaque flux). Un appel par thread à la fois.</summary>
    [ThreadStatic] private static Huff? _tsLen, _tsDist, _tsCodeLen;

    private sealed class State
    {
        private readonly byte[] _s; private readonly int _end; private readonly int _max;
        public int Pos; private ulong _bitBuf; private int _bitCnt;
        public byte[] Out; public int OutLen;

        // Les références arrière ne lisent que ce que ce flux a déjà écrit (dist <= OutLen) : un tampon non vierge est sans effet.
        public State(byte[] s, int pos, int end, int max, byte[] output) { _s = s; Pos = pos; _end = end; _max = max; Out = output; }

        /// <summary>Remplit le tampon de bits d'octets entiers tant qu'il y a de la place et des données (lecture anticipée : voir <see cref="Settle"/>).</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void Refill()
        {
            if (Pos + 8 <= _end)
            {
                // lecture de 8 octets d'un coup : seuls les octets entiers qui tiennent sont comptés, les bits du dessus sont les bons bits
                // du flux et seront de nouveau superposés à l'identique au prochain remplissage
                _bitBuf |= BinaryPrimitives.ReadUInt64LittleEndian(_s.AsSpan(Pos)) << _bitCnt;
                int adv = (63 - _bitCnt) >> 3;
                Pos += adv; _bitCnt += adv << 3;
                return;
            }
            while (_bitCnt <= 56 && Pos < _end) { _bitBuf |= (ulong)_s[Pos++] << _bitCnt; _bitCnt += 8; }
        }

        /// <summary>
        /// Rend les octets entiers lus d'avance et vide le tampon : <see cref="Pos"/> redevient la position après le dernier octet
        /// <i>entamé</i>, comme le faisait la lecture bit par bit (les bits restants d'un octet entamé sont perdus).
        /// </summary>
        public void Settle()
        {
            Pos -= _bitCnt >> 3;
            _bitBuf = 0; _bitCnt = 0;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private int Bits(int n)
        {
            if (_bitCnt < n) { Refill(); if (_bitCnt < n) throw new InflateException { Truncated = true }; }
            int v = (int)(_bitBuf & ((1UL << n) - 1));
            _bitBuf >>= n; _bitCnt -= n;
            return v;
        }

        /// <summary>
        /// Décode un symbole par la table. Une entrée vide signifie qu'aucun code ne correspond : le décodage bit par bit ne le constatait
        /// qu'après 15 bits, d'où « invalide » seulement si 15 bits sont disponibles, « tronqué » sinon ; de même si le code trouvé est plus long que les bits restants.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private int Decode(Huff h)
        {
            if (_bitCnt < 15) Refill();
            int e = h.Table[(int)(_bitBuf & (uint)h.Mask)];
            int len = e & 15;
            if (len == 0)
            {
                if (_bitCnt >= 15) throw new InflateException();
                throw new InflateException { Truncated = true };
            }
            if (len > _bitCnt) throw new InflateException { Truncated = true };
            _bitBuf >>= len; _bitCnt -= len;
            return e >> 4;
        }

        /// <summary>Vérifie qu'on peut écrire <paramref name="extra"/> octets de plus (plafond de sortie) et agrandit le tampon si besoin.</summary>
        private void Reserve(int extra)
        {
            long need = (long)OutLen + extra;
            if (need > _max) throw new InflateException();
            if (need > Out.Length) Array.Resize(ref Out, (int)Math.Max(need, Math.Min((long)_max, (long)Out.Length * 2)));
        }

        public void Run()
        {
            bool last;
            do
            {
                last = Bits(1) == 1;
                switch (Bits(2))
                {
                    case 0: Stored(); break;
                    case 1: Codes(FixedLen, FixedDist); break;
                    case 2: Dynamic(); break;
                    default: throw new InflateException();
                }
            } while (!last);
        }

        private void Stored()
        {
            Settle();                                   // les bits restants de l'octet entamé sont abandonnés
            if (Pos + 4 > _end) throw new InflateException { Truncated = true };
            int len = _s[Pos] | _s[Pos + 1] << 8, nlen = _s[Pos + 2] | _s[Pos + 3] << 8;
            Pos += 4;
            if (len != (~nlen & 0xFFFF)) throw new InflateException();
            if (Pos + len > _end) throw new InflateException { Truncated = true };
            Reserve(len);
            Buffer.BlockCopy(_s, Pos, Out, OutLen, len);
            OutLen += len; Pos += len;
        }

        private void Dynamic()
        {
            int nlen = Bits(5) + 257, ndist = Bits(5) + 1, ncode = Bits(4) + 4;
            if (nlen > 286 || ndist > 30) throw new InflateException();
            var lengths = new short[320];
            for (int i = 0; i < ncode; i++) lengths[Order[i]] = (short)Bits(3);
            var lencode = _tsCodeLen ??= new Huff(320);
            if (lencode.Build(lengths, 0, 19) != 0) throw new InflateException();
            lencode.BuildTable();
            int idx = 0;
            while (idx < nlen + ndist)
            {
                int sym = Decode(lencode);
                if (sym < 16) lengths[idx++] = (short)sym;
                else
                {
                    short len = 0;
                    if (sym == 16) { if (idx == 0) throw new InflateException(); len = lengths[idx - 1]; sym = 3 + Bits(2); }
                    else if (sym == 17) sym = 3 + Bits(3);
                    else sym = 11 + Bits(7);
                    if (idx + sym > nlen + ndist) throw new InflateException();
                    while (sym-- > 0) lengths[idx++] = len;
                }
            }
            if (lengths[256] == 0) throw new InflateException();
            var lc = _tsLen ??= new Huff(288);
            int err = lc.Build(lengths, 0, nlen);
            if (err < 0 || (err > 0 && nlen - lc.Count[0] != 1)) throw new InflateException();
            lc.BuildTable();
            var dc = _tsDist ??= new Huff(30);
            err = dc.Build(lengths, nlen, ndist);
            if (err < 0 || (err > 0 && ndist - dc.Count[0] != 1)) throw new InflateException();
            dc.BuildTable();
            Codes(lc, dc);
        }

        private void Codes(Huff lc, Huff dc)
        {
            while (true)
            {
                int sym = Decode(lc);
                if (sym < 256)
                {
                    if (OutLen == Out.Length) Reserve(1);          // cas courant : place disponible, pas d'appel
                    else if (OutLen >= _max) throw new InflateException();
                    Out[OutLen++] = (byte)sym;
                }
                else if (sym == 256) return;
                else
                {
                    sym -= 257;
                    if (sym >= 29) throw new InflateException();
                    int len = LBase[sym] + Bits(LExt[sym]);
                    int ds = Decode(dc);
                    if (ds >= 30) throw new InflateException();
                    int dist = DBase[ds] + Bits(DExt[ds]);
                    if (dist > OutLen) throw new InflateException();
                    Reserve(len);
                    int from = OutLen - dist;
                    if (dist >= len) Buffer.BlockCopy(Out, from, Out, OutLen, len);   // pas de chevauchement
                    else if (dist == 1) Out.AsSpan(OutLen, len).Fill(Out[from]);          // répétition d'un seul octet
                    else
                    {
                        // chevauchement : motif de période dist. Le bloc copié double à chaque tour, toujours par multiples de la période.
                        for (int done = 0; done < len;)
                        {
                            int n = Math.Min(len - done, dist + done);
                            Buffer.BlockCopy(Out, from, Out, OutLen + done, n);
                            done += n;
                        }
                    }
                    OutLen += len;
                }
            }
        }
    }
}
