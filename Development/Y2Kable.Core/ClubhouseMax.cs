namespace Y2Kable.Core;

// Use the Archive channel VIN to distinguish it from a local channel with the same name.
public static class ClubhouseMax
{
    public static readonly Guid Vin=new("583a9539-c615-59dd-a743-1619498fd799");
    public static readonly (string Name, Guid Vin)[] Required=[("Cartoon Clubhouse",new("b72fb31c-77b4-4b90-9a21-95306c27c3ef"))];
    static readonly HashSet<string> Daytime=[
        "860bd9b7e51af25ee3727bcadc741676e618ef1c52f77348d760c2da21f1b8a7", // Animaniacs
        "6c20d8c0227d47e935fa7a26c7e3f4fd2d64d3387534a54daf6b64229df96096", // Batman & Mr. Freeze: SubZero
        "beabaef6533aa79f6a20ff24f45bc4eb1aa3c0cc4aefae02b8a17ad81beaf7a7", // Batman: Mask of the Phantasm
        "8e72e634f5fe1aa84fbb50a6a6e23f40c7b3d63a7523084df4f5861932da8821", // ChalkZone
        "981282984d59ca27cb3504c136c2765abaf80939b23243950ac514b8fafb7baf", // Codename: Kids Next Door
        "aa1cda9fb50938bfd033eb7b79c4fc0b3ec87a18433bfa02c8d5a68f2c3157e2", // Doug
        "6d499536cf7fdd1b3ba18384e371c72ba4394b9cbc80942aa0bb9f473202ae10", // Doug's 1st Movie
        "2c2dd322004f113308700cf2efbe9d0b6199da0a65ae6a3981ba0222aad2435f", // Dragon Ball
        "9cbbbf709b07d7a326e68027da9c88a506a8a7fa2b03ec5a5534133481112379", // Dragon Ball Z
        "0ca8ea969e50d9bddaf553942dd4dd1bd1c1669be0a4d183c6789eb6d2c83a12", // Duck Dodgers
        "3cdef19a342927855c2d6748fba30ed5880985b43889d5f84ce9ed73080c61a9", // Invader ZIM
        "45b86b6fa73f10e843c4fc6db6eada25d1210a01441efc19d004c3dc813ddb0e", // KaBlam!
        "b835f39fb9d6704532debb0e653fb08e45d0cb1db2c872433de381bf16a45702", // Men in Black: The Series
        "48b7c05d1970127ad2ec5a17b75481d8434411224ad4674988ab1d2e177b48e8", // Pokémon
        "8fbc495f2b1f279730f1ad177b7fe26b1701229846c954af4e504ce7ec147360", // Rocko's Modern Life
        "968f27eebf91291bdaadbfe4f1e5c7cb804e413fe51644e28af0e643ecefcd87", // SD Gundam Force
        "facdaea1dc6a4c61a39ab422c847edce93e5e8cc68d39a5ee1402ae7f1b8a917", // Scooby-Doo on Zombie Island
        "bb6d2425b630031d0904b2a9b76e344aa1f101c0b7d6c1085f92818deabe5eb2", // SpongeBob SquarePants
        "d8903f07ed5b4d56bd1983c2bfbf3e700e51b44e243196f4db5e44eb0dbe1831", // Teen Titans
        "d0e9a4fc6d427bf1fc2b8191b8a79a01d343baddee4f2f0c9e5fe0cfb6b3892c", // The Henry & June Show
        "6c026708996caaf7bce486866f80cb786d96d4a1323dc34f50c4cf72d3e935fb", // The Powerpuff Girls Movie
        "4aa4d028e80cf25ad4a6317aa9072d595d16ed7c068c465d6ac7eacd5d32fa6a", // Tiny Toon Adventures
    ];
    public static bool Eligible(ArchiveVideo v) => Daytime.Contains(v.ProgramKey) && v.Enabled && !v.IsLibrary &&
        !v.Adult && !v.OutOfRotation && v.Category is "Kids" or "Movie" && v.Blocks is >0 and <=7;
}
