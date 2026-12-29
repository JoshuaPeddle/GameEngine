using GameEngine.Editor.Graph.Desktop;

return args.Contains("--export") ? await Exporter.RunAsync(args) : 1;
