using W4HostConsumer;

await GenericHostScenario.Run(asynchronousDisposal: false);
await GenericHostScenario.Run(asynchronousDisposal: true);
await WebHostScenario.Run();
Console.WriteLine($"W4 host consumer passed on .NET {Environment.Version}.");
