import { installHost } from './hostInterop.js';
import { installKeyboard } from './keyboardInterop.js';
import { installAudio } from './audioInterop.js';
import { dotnet } from './_framework/dotnet.js';

installAudio();

const { getAssemblyExports, getConfig, runMain } = await dotnet.create();
const config = getConfig();
const exports = await getAssemblyExports(config.mainAssemblyName);
installKeyboard(exports.KeyboardInterop);
installHost(exports.BrowserHost);
await runMain(config.mainAssemblyName, []);
