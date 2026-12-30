# A sandbox an agent can make games in: no display, no GPU, no network and no Mac needed.
# The image is built with a network, which leaves every package a new game needs in the NuGet
# cache; from then on it works without one. CI runs the end-to-end tests in it that way:
#   docker build -f mcp.Dockerfile -t gameengine-mcp . && docker run --rm --network none gameengine-mcp
FROM mcr.microsoft.com/dotnet/sdk:10.0
RUN apt-get update \
 && apt-get install -y --no-install-recommends libfontconfig1 fonts-dejavu-core procps \
 && rm -rf /var/lib/apt/lists/*
WORKDIR /work
COPY . .
ENV GAMEENGINE_PACKAGES=/opt/gameengine-mcp/engine-packages
RUN dotnet publish GameEngine.Editor.Mcp -c Release -o /opt/gameengine-mcp --nologo
RUN dotnet build GameEngine.Editor.Mcp.Tests -c Release --nologo
RUN dotnet test GameEngine.Editor.Mcp.Tests -c Release --no-build --nologo --filter "Name~ANewGameBuilds|Name~TheProjectsOwnTests|Name~ADesktopPackage"
CMD ["dotnet", "test", "GameEngine.Editor.Mcp.Tests", "-c", "Release", "--no-build", "--nologo", "--logger", "console;verbosity=normal"]
