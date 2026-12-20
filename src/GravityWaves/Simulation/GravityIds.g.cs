// Written by tools/gravity/make_gravity_gun.py: the ids of the Gravity Wave Gun's content. Don't edit.
using System;

namespace GridRobotics.Gravity;

/// <summary>The Gravity Wave Gun's content's ids (tools/gravity/make_gravity_gun.py).</summary>
public static class GravityIds
{
    /// <summary>the gun in hand, in the server's scene</summary>
    public static readonly Guid GunServerComposition = new("11171c83-8f71-5b1f-3e78-ebfe5fa34844");

    /// <summary>the gun in hand, in a client's scene</summary>
    public static readonly Guid GunClientComposition = new("a17ee07a-c523-d85d-0818-82f0987e2bcf");

    /// <summary>the gun as an item</summary>
    public static readonly Guid GunItem = new("3f043f50-7e8b-bc7d-b4cb-1a275325696c");

    /// <summary>its ammo</summary>
    public static readonly Guid AmmoItem = new("efa68232-51c6-3aa5-6ad5-096b804aa862");

    /// <summary>its own round (harmless, unseen)</summary>
    public static readonly Guid Round = new("acbb8ddb-57b9-1b8a-648e-3f6a9bb5f3d0");

    /// <summary>the spark round fired into the grip (sparks.py)</summary>
    public static readonly Guid SparkRound = new("1a0ed76f-f5e2-b4c1-44c1-1954285719b9");

    /// <summary>where the beam leaves the gun, in its model's axes (the orb's front: the forge's barrel)</summary>
    public const float BarrelX = 0.0f, BarrelY = 0.01f, BarrelZ = -0.40474f;

    /// <summary>the colours the gun's lights and orb come in (sRGB as 0xRRGGBB; the first its own green, in place
    /// with no suit colour to take)</summary>
    public static readonly int[] Palette = { 0x9CFF00, 0x28FF5A, 0x96FFAA, 0xFFFFFF, 0xFF2020, 0xFF7818, 0xFFC430, 0xFFF028, 0x00E6FF, 0x6EA0FF, 0x1E78FF, 0x7850FF, 0xBE3CFF, 0xFF46BE, 0x40FF00, 0x00FF00, 0x00FF80, 0x00FFBF, 0x0000FF, 0x4000FF, 0x8000FF, 0xBF00FF, 0xFF00FF, 0xFF00BF, 0xFF0080, 0xFF0040, 0xFF7040, 0xCFFF40, 0x70FF40, 0x40FFCF, 0x40CFFF, 0xFF4070, 0xFF8080, 0xFFBF80, 0xFFFF80, 0xBFFF80, 0x80FFFF, 0x8080FF, 0xBF80FF, 0xFF80FF, 0xFF80BF, 0xFFDFBF, 0xDFFFBF, 0xBFDFFF, 0xDFBFFF, 0xFFBFDF };

    /// <summary>the palette's names (the log's)</summary>
    public static readonly string[] PaletteNames = { "Green", "Emerald", "Mint", "White", "Red", "Orange", "Gold", "Yellow", "Cyan", "Sky", "Blue", "Violet", "Purple", "Pink", "Leaf", "TrueGreen", "Spring", "Seafoam", "Ultramarine", "Indigo", "Iris", "Amethyst", "Magenta", "Fuchsia", "Rose", "Crimson", "SoftVermilion", "SoftCitron", "SoftLeaf", "SoftSeafoam", "SoftCerulean", "SoftCrimson", "PaleRed", "PaleTangerine", "PaleYellow", "PaleChartreuse", "PaleAqua", "PaleUltramarine", "PaleIris", "PaleMagenta", "PaleRose", "PastelTangerine", "PastelChartreuse", "PastelAzure", "PastelIris", "PastelRose" };

    /// <summary>the gun's lights in each colour: its parts' compositions (children of the gun in a client's scene)</summary>
    public static readonly Guid[] GlowParts = { new("50ac1892-86ff-d283-645d-95f29a0c6169"), new("744ee5d4-b1bb-10e7-34da-e38bd894858f"), new("7ea179dc-4189-d03b-2b38-a92a5a1ec1c6"), new("e0525ce9-ebc3-4fdf-4348-5455f0fa6bea"), new("7dcaf7ac-7492-67df-37ae-b24773e5f2ea"), new("92c0ada0-5efc-a879-f8f2-49750e2779c0"), new("a4d3caaa-911c-6628-b56c-845fd733d5df"), new("dae2729c-6f20-c5be-bc51-56ebbe139d05"), new("6073619b-cb90-b4ee-429f-5b79ea7d7fc4"), new("00104d36-837a-fbab-b0ca-e5b5aee883b1"), new("f2817bfd-c4c0-07fb-989e-63458680e27a"), new("b6890a0f-09f5-f31c-82d7-3d1fbcb363dd"), new("7fd0e735-bdb9-a8d3-c9b6-63266e2dccb7"), new("e31ca71b-93e9-9fac-1a6b-2e6e01d2b9a4"), new("068e88ce-cae3-aec2-ff95-30badd84222b"), new("c129197f-21de-5b27-85dd-93bf59b3b247"), new("8153688e-dfa9-21c1-e85f-cceb5480a907"), new("1eb7d236-b81b-e690-eee1-56d6dbafbdbb"), new("e56bbe4c-e809-048d-bb77-975a9394b004"), new("6cc45eeb-b854-9bc2-35c9-96057034cec4"), new("6d5e5584-6a21-85b2-ac0b-dbf786acd280"), new("5023862b-f1bd-f0f4-4d34-cb5085078494"), new("ec144689-5008-1e2e-c370-2be04a9125e5"), new("ae03d2f4-8ef4-8cd6-2ce0-09a9f5e8a03e"), new("f3a76a6d-f786-b00f-9116-90f6872bba30"), new("75bf60a7-190c-b991-e1d7-a726c2c934a2"), new("8ec22126-cfed-e60c-f89c-3b56823177bc"), new("ff978fdd-1789-816d-717f-99352663aff4"), new("57d56790-7c69-f850-b132-e0f28c077c3e"), new("db0ce680-2c72-dd5d-86e2-69099d5d0247"), new("49e3339c-a344-ff55-1314-1a3effa38f13"), new("4f40ee0e-053a-3ab8-b6f3-7451beabf763"), new("e3b257b8-dc38-800f-1d0c-de0699f9cbdd"), new("fdf24839-7013-8727-b50f-9ef9bff30492"), new("ef552584-3d0e-8ec9-558f-06678fe09abd"), new("b0b2768f-ad5f-b1c5-4c68-542a51f84673"), new("d3be0b19-ae46-de8b-1203-bacee1a68eae"), new("343ca4e1-2f2b-c82f-1a94-cfba3be79687"), new("2c8db498-14dd-6bff-7439-686c965d132d"), new("9df700b1-d069-e59e-add3-bf17bc13e6cc"), new("86f24f10-aba7-f9c9-f3a2-afe364d775b7"), new("9abae5dc-ff94-b600-6c92-230f5c9485aa"), new("7b38b86b-7704-4ef9-e2e8-94d26160a407"), new("8299bfc7-ba0b-0671-39cb-a2f0ca86169f"), new("9553a4d4-0d17-0444-0ec3-a91b6f81964a"), new("09329531-4e9f-9296-379e-60ff19cd4f25") };

    /// <summary>its orb in each colour (its parts' compositions)</summary>
    public static readonly Guid[] OrbParts = { new("051b4b6e-d692-53a1-552b-371b02de0a41"), new("ed6a5cc3-19ee-19e9-d30d-c23f00a82099"), new("af8f969c-5490-95a8-3d25-2b2fd1a217af"), new("bd103f47-9c23-566a-7437-59f97b7e4458"), new("d2387e02-a475-7c11-237a-35a7257b0a32"), new("7d44c30b-56e7-644a-2d29-5f39e6041ddd"), new("2dd44257-847e-45a2-f3d1-cee5679603a1"), new("c61300aa-0b42-246c-94a3-227073524ef1"), new("5bedf6a3-2b1d-d1dc-22ef-9a348d564e0b"), new("932da602-21dc-3b64-d1e5-983587a376ab"), new("e6f15040-2f3d-1e5f-3ffc-02827ac75827"), new("0c00ceef-b543-0d52-2b2a-e9c6cde2aff4"), new("fabe2f08-d4f9-2272-3d71-315e374bf896"), new("5db104ec-3db6-3f7f-14ca-887f215ca5b4"), new("cbadc62e-e3ab-dd44-c5a4-b62ab9aa5bb0"), new("b12f0e36-a994-37fc-4855-3b891dbae173"), new("c48d9eda-4651-8265-7a89-5162acabd8bf"), new("321fca29-14c2-d1f5-3c50-602b3b40a980"), new("21ea686c-6729-591e-9a60-60e9b6a8d5f1"), new("b6e82592-71ea-5a68-c204-7f78af0d6824"), new("85185f19-7baf-72d6-7faf-8399d43423bd"), new("24ea0d3c-64ee-47af-2e43-ed56670395f4"), new("aec131b1-d45f-f017-5c38-0680538204c9"), new("09b0e31a-ca60-2579-2f11-df01e2862e5b"), new("dbb6e6a9-6b04-b55f-5223-51fc94c62c22"), new("a6df70a3-13c4-28cf-2afc-1fa9831bdec7"), new("9744ade1-9f64-7a29-8bf5-fdb5b6e97a70"), new("3ab010ad-983b-e032-a817-7edae99960db"), new("6e5be174-f50b-3f5d-e9d6-419601be1782"), new("b02a14a3-3e6e-62e1-8698-3a7f5421c507"), new("f966d90f-9a73-8a03-429c-091a664570ce"), new("b13a91f2-55b9-908d-a061-4e3968dbdba9"), new("20e9ee72-6064-963b-16f5-9e2b44304e99"), new("d5a2ca2d-7056-4162-a5b2-f294cea1196c"), new("18f0e5ca-71b9-0486-b366-4206ce136681"), new("daa2a6e5-3f0d-777e-eb3c-9a26c575d5d4"), new("9bdd4296-16ba-3230-87f0-3506501f8178"), new("bcc96f1e-8699-1e50-970c-4c8da72a36d0"), new("fe060dbc-df59-bcda-eb54-05e385666dd5"), new("3fe1c91d-3fa1-7652-b252-5a728fdd8474"), new("f8bf379a-e33d-c27a-4d0b-ea8e6d4d98a0"), new("d9094e6b-e2f0-2301-070c-d475388f28cc"), new("03885db9-78f2-91a8-b288-d1814518106e"), new("b6d12453-9e7d-6513-0a24-d9e69d6c527b"), new("9bdc5fce-21a5-d80e-d5f2-938887958207"), new("979d02a0-4347-db29-7ac1-48444e911c6b") };

    /// <summary>where the orb sits on the gun, in its model's axes</summary>
    public const float OrbX = 0.0f, OrbY = 0.01f, OrbZ = -0.35f;

    /// <summary>where the colours not shown are kept (m, in the gun's axes: far out of sight)</summary>
    public const float HiddenX = 0.0f, HiddenY = -5000.0f, HiddenZ = 0.0f;
}
