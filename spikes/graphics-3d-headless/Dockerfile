# The proof on a machine with no GPU, display or network:
#   dotnet publish spikes/graphics-3d-headless -c Release -r linux-x64 --self-contained false -o app
#   docker build -t headless3d -f spikes/graphics-3d-headless/Dockerfile .
#   docker run --rm --network none --cap-drop ALL --user 1000 -v "$PWD/out:/out" headless3d all /out
FROM mcr.microsoft.com/dotnet/sdk:10.0
RUN apt-get update && apt-get install -y --no-install-recommends libc++1 libfontconfig1 fonts-dejavu-core && rm -rf /var/lib/apt/lists/*
COPY app /app
ENTRYPOINT ["dotnet", "/app/HeadlessSpike.dll"]
