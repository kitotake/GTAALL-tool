using GtaAll.Archives;
using static Rpf7Synth;
using static T;

/// <summary>
/// RPF7 : mémoire bornée face aux index piégés (fiche P7-7). Archives synthétiques uniquement.
/// </summary>
static class Rpf7LimitsTests
{
    public static void Run()
    {
        var dir = TempDir("rpf7limites");

        // 63 dossiers de 255 caractères : chaque fichier porte un chemin de 16 000 caractères. 100 000 fichiers épuisaient la mémoire.
        var bomb = Save(dir, "profonde.rpf", Deep(63, 255, 5000));
        Check(Refused<InvalidDataException>(() => new Rpf7Container(bomb), out var why) && why.Contains("cumulés"),
            "index piégé (chemins énormes, 80 Ko sur disque) : refusé avant d'épuiser la mémoire");

        using var deep = new Rpf7Container(Save(dir, "correcte.rpf", Deep(20, 100, 2000)));
        var files = deep.EnumerateFiles("").ToList();
        Check(files.Count == 2000 && files.All(f => f.Unavailable == null && f.Path.Length > 2000),
            "arborescence profonde mais raisonnable (4 millions de caractères) : ouverte, tous les fichiers disponibles");

        // Deux dossiers dont le fichier vise le même décalage de nom : une seule chaîne doit être décodée.
        var names = new MemoryStream();
        names.WriteByte(0);
        uint d1 = Name(names, "un"), d2 = Name(names, "deux"), shared = Name(names, "partage.bin");
        var records = new uint[]
        {
            0, 0x7FFFFF00, 1, 2,   d1, 0x7FFFFF00, 3, 1,   d2, 0x7FFFFF00, 4, 1,   shared, 0, 0, 0,   shared, 0, 0, 0,
        };
        using var two = new Rpf7Container(Save(dir, "partage.rpf", Image(records, names.ToArray(), new())));
        var both = two.EnumerateFiles("").ToList();
        Check(both.Count == 2 && both.All(f => f.Name == "partage.bin") && ReferenceEquals(both[0].Name, both[1].Name),
            "nom partagé par plusieurs entrées : décodé une seule fois");
    }
}
