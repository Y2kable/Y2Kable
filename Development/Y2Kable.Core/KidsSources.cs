namespace Y2Kable.Core;

// Only starter-owned, in-rotation Archive recordings from these Programs are eligible.
// Keep the selection with the application so imported packages cannot request other libraries.
public static class KidsSources
{
    public static readonly Guid Vin = new("3e4da960-1d34-56ce-9011-72db0c6bc26a");
    public static readonly (string Name, Guid Vin)[] Required = [
        ("SHURIKEN", new("6cb62d38-9fb0-5be7-845e-a63910f573a0")),
        ("Xtreme", new("a8f2ca88-a5a4-4f96-a3e7-dac4b0dbaeac"))
    ];
    static readonly HashSet<string> Shuriken = [
        "84d0ad510a399391a81930e8edec0a15a53becf2d405a85afe93001a9c1602a3", // Bakugan Battle Brawlers
        "8bb0e079afb23035fd08e0389fb138f2553693bc2c752b86c1d204a291027f27", // Bakugan: Gundalian Invaders
        "32410768a48e654b6e25fea08766773f6de2d39557474c791e2b03906c6cd758", // Bakugan: New Vestroia
        "c5ae8ce4230d48df2fb337eb62d032b04a2fd7b5a64e8cc2df60e477f9375238", // Beyblade: Fierce Battle
        "039bf6fe58c0d42bc0e708a68f999380297bae834fd7a17e42a073e9e221d84e", // Beyblade: Metal Fusion
        "a2bece462ce085e0e6b6ccf7167b1e10d9b5a77e11a8c82fd9a4771561fd3592", // Digimon Adventure
        "202cd7a52133e915a4d9b27a6605c720639053cf8b70441f9deab229923679d8", // Digimon Adventure 02
        "db2753924e09bf9c121f170073f359f9923e85072bc1607f7d7afb31baec2672", // Digimon Frontier
        "37cebbf88c0c767338ad5499b55ecb7e5f63259bd5a9ef89202e371d8f56b066", // Digimon Tamers
        "8222f7eee2bcaade88d3d00edcf4446df39b03ba7f7d8c703cb120b9d48d022e", // Digimon: The Movie
        "0c4dbbf55ccd105211f78afbc8d1bc6eca882aeb8e271fdcf615b4e73cd42138", // Duel Masters
        "ff196ac345ca68e80947f44c15588b3c855c7fb2d728011928ce75fa63a4cc0e", // Fighting Foodons
        "973031b68b5b13187b9d9ecd103fbe6a2b4f462c13178b7acba8a521aa704e1e", // Medabots
        "9ffe2edaa656ecdcf59c5dd503b0ec4b977db171de7ef319ad662c8be1bb0643", // Mega Man Star Force
        "c3b410a16297c91cdadad7e6c3e3a0402a60ad8d4635e98d94d5f9aeaa1b8104", // MegaMan NT Warrior
        "c8d356b4a9770869b999c7f5a162ab6efb1ae3a38e67e6f7d6f19fc99f265ccb", // Pokémon the Movie 2000
        "6dfb1abdf122f799927a965c36046c4385f63e0383d305f27ad9e1cd8fe9f4d7", // Pokémon: Indigo League
        "2775f7f0d71fd9275fc58c19618497e06edc8f5dea14c4056f83aa512c7aaf73", // Pokémon: Mewtwo Returns
        "018e5a14be508bcdf72e9a3d147e6683cf0fd1f0fb547a5e5c32fde46e2d13e3", // Pokémon: The First Movie
        "46aa3f58d31c3cf85e56bd54f3e0a6d1ffb12024931486512e28e705b4c785a7", // Ultimate Muscle
        "78e6c304136a27a1623995114f9998d25f91049aa08d17ffc2c6440d50881c18", // Yu-Gi-Oh! 5D’s
        "03b8782648ca102fede67b6d5434de68ab2e6382d5f3cef59d87ab2eb51b5b62", // Yu-Gi-Oh! Duel Monsters
        "10d7ca93e88b9097718b0e4cb4158e05e5d0dfd14ec675d00c544596d5970af7", // Yu-Gi-Oh! The Movie: Pyramid of Light
        "253a9d340e4a5ce5637208d7d956c90a8729dc73ebe15567f0ce20f03708e846", // Zatch Bell!
        "9bc505b562b3b89485ec8cade03cba5d08b94130e6c10e757c8eab5b49b030c5", // Zoids: Chaotic Century
    ];
    static readonly HashSet<string> Xtreme = [
        "da5f4753acb96dc8e07f8caf0b17c1d3cca8de9c9ebf97b0f3bf652794ee2817", // Batman & Mr. Freeze: SubZero
        "ee672f7d381449aac9bb1f2202bcffb78e78b7294aa9fcffc6aabbfd73a001fb", // Batman: Mask of the Phantasm
        "48cc34120e3c4f5a0ce900a209a8c5ce8cfa3871f27a04429528afc656a65d2d", // Batman: The Animated Series
        "d1dbca1e1bb66b94a9fa97305d16c3f4e4e7189667a7d2c21c66fc1b793e2bb0", // Beast Machines: Transformers
        "d7258872936c625490a9f5899e809db34df1e95d47672360db730968ceed396b", // Beast Wars: Transformers
        "5dfc4d28d2918a8a9078f37e0f0ef1c8f11bc628b1bf28f774cb9189e86c57e7", // Earthworm Jim
        "c9c95feb77030073577e2481cbddd45e1d5ff7ee17bc100a53f91a8f9ecf5424", // Extreme Ghostbusters
        "b1527fd60b4adec752ea6f570f2eae597509197e8ad80eafce710ebdf35dc0bf", // Freakazoid!
        "841c1d869427af73acf790fadae0c39cdd511697bdac7d154349bb4f0a6bbc46", // Road Rovers
        "0bf839236e5fa94846305f0db380db902ac8a6cc588700a574a500f240ecd962", // The Avengers: United They Stand
        "7c709342e39d1c2c7e116cd2ee278918b5e021a68c9660fe87ace902bfb9dcbb", // The New Batman Adventures
        "7f56e52e6b1b05c665e7ae70a4d1d7a127d06e970426f543891ce8d5e6ca38fa", // The Tick
        "8330734d207ae2d8e26c8326e08302de62417f0725934efc7d286d4557daa767", // X-Men: The Animated Series
    ];
    static HashSet<string> Keys(Guid vin) => vin==Required[0].Vin ? Shuriken :
        vin==Required[1].Vin ? Xtreme : throw new ArgumentException("Unknown source.");
    public static bool HasProgram(string key) => Shuriken.Contains(key)||Xtreme.Contains(key);
    public static bool HasRequiredPrograms(Guid vin,ArchiveChannel source) =>
        Keys(vin).IsSubsetOf(source.Videos.Where(v=>!v.IsLibrary).Select(v=>v.ProgramKey));
    public static bool Eligible(Guid vin,ArchiveVideo v) =>
        !v.IsLibrary && v.Enabled && !v.OutOfRotation && !v.Adult && v.Year is not >2011 &&
        v.Category is "Kids" or "Movie" && Keys(vin).Contains(v.ProgramKey);

    public static ArchiveVideo Project(ArchiveChannel channel,ArchiveVideo v,ArchiveVideo? own)
    {
        var key=v.ProgramKey;
        var spot=channel.LinkedBumpers?.GetValueOrDefault(key);
        // A series supplemented by this channel (Duel Monsters) uses its own assignment in rotation.
        return v with {
            // SHURIKEN uses absolute numbering for Duel Monsters 205. Sort it after season two.
            Season=own!=null && v.Id=="fc1185ac9dda2f8887d82145eda40624f076c4c248e6cd2dbe49624d24cdaf4e" && v.Season is null ? 5 : v.Season,
            Show=own?.Show??v.Show, Mode=own?.Mode??(v.Category=="Movie"?"random-single":"sequential"),
            Frequency=own?.Frequency??channel.AtlasRarity!.GetValueOrDefault(key,50),
            Blocks=own?.Blocks??0, DaypartWeights=own?.DaypartWeights, Placement=null, IncludeOnDemand=false,
            Tags=v.Tags.Where(t=>!AiringFrequency.IsTag(t)).ToArray(),
            ProgramTags=v.ProgramTags.Where(t=>!AiringFrequency.IsTag(t)).ToArray(),
            PreShowBumpers=own?.PreShowBumpers??(spot is null?[]:[new ProgramBumper(spot)])
        };
    }
}
