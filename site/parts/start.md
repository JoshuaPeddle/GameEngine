### 1. Ask your assistant to set it up

Open the assistant on your computer and give it this:

> Read {{site}}agents.md and set up {{name}} for me. Tell me before you install anything.

{{^published}}
{{name}} is new and has no installer yet, so your assistant puts it together from the source code. It needs the free [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) and git, and will tell you if one is missing.
{{/published}}
{{#published}}
It needs the free [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0), and will tell you if that is missing.
{{/published}}

### 2. Describe your game

Start a new conversation with the assistant, so that it sees its new tools, and say what you want. For example:

> Use the {{command}} tools to make me a game. I am a lighthouse keeper turning a beam of light to guide boats past rocks, and it gets busier over time. Play it yourself, fix what is not fun, and build a desktop package.

### 3. Play it, and ask for changes

The assistant tells you where the game is. Play it, then say what to change: "the boats are too fast", "make the sea darker".
