{{#published}}
```bash
dotnet tool install --global {{id}}
```
{{/published}}
{{^published}}
The tool is **not on nuget.org yet**. Until it is, build it from source. This takes a few minutes. First get the source, then build the tool. The last line installs the package you just made, from that folder and from nowhere else:

```bash
git clone {{repo}}.git
cd {{repoName}}
```

```bash
dotnet run site/build.cs -- records 0.1.0-trial
dotnet pack {{serverProject}} -c Release -p:Version=0.1.0-trial -o ~/.{{command}}/feed
dotnet tool install --global {{id}} --version 0.1.0-trial --source ~/.{{command}}/feed
```

To build a newer one later, use a new version number, such as `0.1.1-trial`, in all three places, and `dotnet tool update` in the last line. NuGet keeps what it has seen: with the old number, new games would get the old engine.
{{/published}}

`{{command}} --help` should now answer. If the shell cannot find it, see [the command is not found]({{site}}agents.md#the-command-is-not-found).
