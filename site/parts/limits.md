**An agent can** make a new project, write scenes in C# and levels in JSON, draw pixel art and vector pictures, make simple sound effects, play the game with scripted input, look at screenshots, read the game's state, write and run tests, undo any change, and build packages for the desktop, the browser and Android.

**It cannot, today:**

- **Make 3D games.** The tools are for 2D only. A separate set of 3D tools is planned and does not exist yet.
- **Promise an iPhone build.** Every project has an iOS version, but no iPhone build has been proven yet.
- **Hear.** An agent can check that a sound was played, not what it sounds like.
- **Give a Mac or Linux game sound on its own.** Players need a separate library, SDL2_mixer. Without it the game runs silently.
- **Change the title or icon of the desktop window.** The app's own icon can be changed.
- **Publish.** Nothing is ever uploaded. Store accounts and signing certificates are yours to arrange.

**Not tested by anyone yet:** running the Windows packages, installing the Android packages on a phone, and running the tools on Windows.
