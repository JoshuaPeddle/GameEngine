{{#published}}
```bash
dotnet tool install --global {{id}}
```

`{{command}} --help` should now answer. If the shell cannot find it, see [the command is not found]({{site}}agents.md#the-command-is-not-found).
{{/published}}
{{^published}}
The tool is **not on nuget.org yet**, so there is no install command to give you. Until there is, build it from source. This takes a few minutes and puts everything in one folder:

```bash
git clone {{repo}}.git
cd {{repoName}}
{{^merged}}
git fetch origin pull/{{pullRequest}}/head
git checkout FETCH_HEAD
{{/merged}}
dotnet publish {{serverProject}} -c Release -o ~/.{{command}}/mcp
```
{{^merged}}

The two `git` lines in the middle fetch [pull request {{pullRequest}}]({{repo}}/pull/{{pullRequest}}), because the agent tools are still under review and not in the main branch.
{{/merged}}
{{/published}}
