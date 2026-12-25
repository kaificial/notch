using Notch.HookShim;

// notch-hook <vendor> <event> (Notch's installer writes this into the agent's hook config)
return await Shim.RunAsync(args, Console.OpenStandardInput(), Console.OpenStandardOutput(), ShimEnvironment.Default).ConfigureAwait(false);
