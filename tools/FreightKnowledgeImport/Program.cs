return args switch
{
    ["--inspect", ..] => DocumentInspector.Run(args[1..]),
    ["--air-plan", ..] or ["--air-apply", ..] => await AirKnowledgeImporter.RunAsync(args),
    _ => await Importer.RunAsync(args)
};
