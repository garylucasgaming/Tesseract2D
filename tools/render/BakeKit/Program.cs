namespace T2D.Tools.BakeKit;

public static class Program
{
    public static int Main(string[] args)
    {
        try
        {
            if (args.Length == 0 || args[0] == "help" || args[0] == "--help" || args[0] == "-h")
            {
                Console.WriteLine("BakeKit — T2D offline pre-render pipeline (Phase 2, plan doc 34).");
                Console.WriteLine("Usage:");
                Console.WriteLine("  bakekit probe <model files...>      Inspect GLB structure (nodes/skins/anims/materials).");
                Console.WriteLine("  bakekit bake <recipe.json>          Bake sprites per recipe into output dir.");
                return 0;
            }

            switch (args[0])
            {
                case "probe":
                    Probe.Run(args.Skip(1).ToArray());
                    return 0;
                case "bake":
                    return Bake.Run(args.Skip(1).ToArray());
                default:
                    Console.Error.WriteLine($"Unknown command '{args[0]}'. See --help.");
                    return ExitCodes.BadArguments;
            }
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("FATAL: " + ex);
            return ExitCodes.Error;
        }
    }
}
