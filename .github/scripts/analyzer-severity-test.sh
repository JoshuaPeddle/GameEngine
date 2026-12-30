#!/usr/bin/env bash
# Builds a game that breaks each soft rule against a packed GameEngine.Core, and checks that the
# rules fail the build only when the game asks. Usage: analyzer-severity-test.sh <feed> <version>
set -euo pipefail

feed=$(cd "$1" && pwd)
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
cd "$work"

cat > nuget.config <<XML
<configuration>
  <packageSources><clear /><add key="local" value="$feed" /><add key="nuget.org" value="https://api.nuget.org/v3/index.json" /></packageSources>
</configuration>
XML
mkdir -p Game/Generated
cat > Game/Game.csproj <<XML
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
    <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
  </PropertyGroup>
  <ItemGroup><PackageReference Include="GameEngine.Core" Version="$2" /></ItemGroup>
</Project>
XML
cat > Game/Game.cs <<'CS'
using GameEngine.Core;
using GameEngine.Core.Components;
using GameEngine.Core.Systems;

public class GameScene : Scene
{
    private int seen;

    public override void Initialize(EntityManager entities, InputManager input, AudioSystem? audio, Action<Scene?> reset)
    {
        var player = entities.CreateEntity("player").With<CInput>();
        input.ActionMapper.MapActionToComponent<CInput>("Go", player, (_, active) => { if (active) seen++; }, oneShot: true);
    }

    public override void Update(EntityManager entities, SystemContainer systems, double deltaSeconds)
    {
        if (entities.GetEntityWithTag("plyaer") != null) seen++;
        seen += File.ReadAllText("a.txt").Length;
        seen += entities.GetEntities().Count(entity => entity.Tag == "player");
    }
}
CS

# A solution of several projects, which MSBuild builds in several processes.
for project in Desktop Tests Tools; do
  mkdir "$project"
  cat > "$project/$project.csproj" <<XML
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
  <ItemGroup><ProjectReference Include="../Game/Game.csproj" /></ItemGroup>
</Project>
XML
done
dotnet new sln -n All > /dev/null
dotnet sln add Game Desktop Tests Tools > /dev/null
solution=$(ls All.sln*)

export RestoreConfigFile="$work/nuget.config"
dotnet restore "$solution" > /dev/null
failures=0

# expect <what is tried> <exit code> <what the build says> [build options]
expect() {
  local name=$1 code=$2 says=$3 actual=0 said
  shift 3
  dotnet build "$target" --no-restore --no-incremental "$@" > out.txt 2>&1 || actual=1
  said=$(grep -oE '(error|warning) GAME00[0-9]' out.txt | sort -u | tr '\n' ' ' | sed 's/ $//' || true)
  if [ "$actual" = "$code" ] && [ "$said" = "$says" ]; then echo "ok: $name"; return; fi
  echo "FAILED: $name. Expected exit $code and '$says', got $actual and '$said'."
  failures=1
}

warnings='warning GAME002 warning GAME004 warning GAME006 warning GAME007'
errors='error GAME002 error GAME004 error GAME006 error GAME007'
target=Game
expect 'warnings as errors in the project' 0 "$warnings"
expect 'warnings as errors on the command line' 0 "$warnings" -p:TreatWarningsAsErrors=true
expect 'WarningsNotAsErrors on the command line' 0 "$warnings" -p:WarningsNotAsErrors=CS0168
expect 'one rule in WarningsAsErrors' 1 'error GAME002 warning GAME004 warning GAME006 warning GAME007' -p:WarningsAsErrors=GAME002
expect '-warnaserror, which fails them' 1 "$errors" -warnaserror
expect '-warnaserror with the soft rules off' 0 '' -warnaserror -p:GameEngineSoftRules=false

target=$solution
expect 'a solution built in parallel' 0 "$warnings"
MSBUILDNOINPROCNODE=1 expect 'a solution built entirely in helper processes' 0 "$warnings"
expect 'a solution with the soft rules off' 0 '' -warnaserror -p:GameEngineSoftRules=false

target=Game
settings() { printf 'root = true\n' > .editorconfig; printf '%s\n' "$@" >> .editorconfig; }
all_as() { for rule in 2 4 6 7; do echo "dotnet_diagnostic.GAME00$rule.severity = $1"; done; }
settings '[*.cs]' "$(all_as error)"
expect 'raised in .editorconfig' 1 "$errors"
expect 'raised in .editorconfig without warnings as errors' 1 "$errors" -p:TreatWarningsAsErrors=false
settings '[*.cs]' "$(all_as none)"
expect 'silenced in .editorconfig' 0 ''
settings '[Game/Generated/**.cs]' "$(all_as none)"
expect 'silenced for one folder in .editorconfig' 0 "$warnings"

exit $failures
