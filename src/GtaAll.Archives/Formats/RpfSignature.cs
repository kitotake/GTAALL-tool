using System.Text;

namespace GtaAll.Archives;

/// <summary>
/// Signature (quatre premiers octets) d'une archive .rpf. Quand elle n'est ni RPF7 ni RPF9, le message dit ce qui a été lu et ce qui est reconnu,
/// au lieu d'un refus sans détail (fiche P7-8) : l'utilisateur voit tout de suite s'il s'agit d'une autre version, d'un fichier chiffré ou d'une
/// archive d'une autre plate-forme.
/// </summary>
public static class RpfSignature
{
    private static readonly byte[] Rpf7OnDisk = { 0x37, 0x46, 0x50, 0x52 };     // « 7FPR »
    private static readonly byte[] Rpf9OnDisk = { 0x39, 0x46, 0x50, 0x52 };     // « 9FPR »

    /// <summary>Les octets lus en hexadécimal, puis en ASCII entre guillemets s'ils sont tous imprimables : « 38 46 50 52 (« 8FPR ») ».</summary>
    public static string Describe(ReadOnlySpan<byte> head)
    {
        if (head.Length > 4) head = head[..4];
        var hex = new StringBuilder();
        bool printable = head.Length > 0;
        foreach (byte b in head)
        {
            if (hex.Length > 0) hex.Append(' ');
            hex.Append(b.ToString("X2"));
            if (b < 0x20 || b > 0x7E) printable = false;
        }
        if (head.Length == 0) return "aucun octet";
        return printable ? $"{hex} (« {Encoding.ASCII.GetString(head)} »)" : hex.ToString();
    }

    /// <summary>Message d'erreur pour une archive dont la signature n'est ni RPF7 ni RPF9.</summary>
    public static string UnknownMessage(ReadOnlySpan<byte> head)
    {
        var message = new StringBuilder($"Signature RPF inconnue : {Describe(head)}. GTAALL lit les archives RPF7 ({Describe(Rpf7OnDisk)}) et RPF9 ({Describe(Rpf9OnDisk)}). ");
        if (IsReversed(head))
            message.Append("La signature lue est celle de RPF7 ou RPF9 à l'envers (« RPF » suivi du chiffre, dans l'ordre des octets) : archive d'une autre plate-forme, ordre des octets inversé ? Non prise en charge. ");
        message.Append("Ce fichier vient d'une autre version du format, est chiffré ou enveloppé, ou n'est pas une archive RPF.");
        return message.ToString();
    }

    private static bool IsReversed(ReadOnlySpan<byte> head) =>
        head.Length >= 4 && head[0] == 0x52 && head[1] == 0x50 && head[2] == 0x46 && head[3] is 0x37 or 0x39;
}
