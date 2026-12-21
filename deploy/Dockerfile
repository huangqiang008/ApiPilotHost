# Build from the portable TestPilot.Api publish folder. Source scans run dotnet build.
FROM mcr.microsoft.com/dotnet/sdk:10.0-noble
WORKDIR /app
COPY *.dll TestPilot.Api.deps.json TestPilot.Api.runtimeconfig.json ./
COPY runtimes/ runtimes/
COPY wwwroot/ wwwroot/
COPY tools/TestPilot.Export/ tools/TestPilot.Export/
RUN test -f wwwroot/.vite/manifest.json && test -f tools/TestPilot.Export/TestPilot.Export.dll \
    && mkdir /state && chown app:app /state
ENV TESTPILOT_DATA_DIR=/state ListenAddress=0.0.0.0 Port=8001
USER app
EXPOSE 8001
ENTRYPOINT ["dotnet", "TestPilot.Api.dll"]
