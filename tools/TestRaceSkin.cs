#:project ../app/AetherFrame.csproj
#:property TargetFramework=net10.0-windows
#:property RuntimeIdentifier=win-x64
#:property PublishAot=false

// Run with dotnet run --file tools/TestRaceSkin.cs. No game files or mods are needed.
using System.Text;
using AetherFrame;

// A model with no vertex declarations and one name in its string table.
static byte[] Model(string skin)
{
    byte[] name = Encoding.ASCII.GetBytes($"/mt_c0201b0001_{skin}.mtrl\0");
    byte[] model = new byte[76 + name.Length];
    BitConverter.GetBytes(name.Length).CopyTo(model, 72);
    name.CopyTo(model, 76);
    return model;
}

foreach (var (wearer, clan, race) in new[] { (801, 7, 201), (1001, 9, 201), (1001, 10, 201), (1601, 13, 1601), (1601, 14, 1601) })
{
    string material = $"chara/human/c{race:d4}/obj/body/b0001/material/v0001/mt_c{race:d4}b0001_bibo.mtrl";
    const string mask = "chara/test_mask.tex";
    List<RaceSkin.Lack> Check(string skin, bool hasMaterial, bool hasMask)
    {
        byte[]? Read(string path) => path switch
        {
            "top.mdl" => Model(skin),
            _ when path == material && hasMaterial => Encoding.ASCII.GetBytes(mask),
            _ => null
        };
        var stock = new RaceSkin.Stock(Read, path => path == mask && hasMask, _ => null);
        return RaceSkin.Apply([], ["top.mdl"], wearer, (byte)clan, stock);
    }

    if (Check("a", false, false).Count != 0 || Check("bibo", true, true).Count != 0 ||
        Check("bibo", false, true) is not [{ Model: "top.mdl", Skin: "bibo", File: "" }] ||
        Check("bibo", true, false) is not [{ Model: "top.mdl", Skin: "bibo", File: mask }])
        throw new Exception($"Unexpected skin lookup for clan {clan} on c{wearer:d4}.");
}
Console.WriteLine("Passed the vanilla, Bibo+ and missing file checks for all five samples.");
