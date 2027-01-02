# Builds the scenario client against a snapshot of the idunno.Bluesky working tree, staged by
# Start-SpacesJetstreamHarness.ps1, so uncommitted SDK changes are exercised.
FROM mcr.microsoft.com/dotnet/sdk:11.0

WORKDIR /src
COPY . .
# Nerdbank.GitVersioning needs a Git repository, so a disposable one is created inside the image.
RUN git init -q \
 && git -c core.safecrlf=false add -A \
 && git -c user.name=harness -c user.email=harness@example.invalid -c commit.gpgsign=false commit -qm snapshot

RUN dotnet build .artifacts/spaces-jetstream/scenario/SpacesJetstreamScenario.csproj -c Debug -p:TargetFrameworks=net10.0 -o /out

# The SDK image has only the .NET 11 runtime.
ENV DOTNET_ROLL_FORWARD=Major
ENTRYPOINT ["dotnet", "/out/SpacesJetstreamScenario.dll"]
