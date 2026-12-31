import { dotnet } from './_framework/dotnet.js';

process.exitCode = await dotnet.run();
