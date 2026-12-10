# syntax=docker/dockerfile:1
# Builds BAQU per the Defra .NET container standards (github.com/DEFRA/defra-docker-dotnetcore).
ARG PARENT_VERSION=2.1.11-dotnet10.0

# Development stage: SDK-based parent image used to restore and publish the app.
FROM defradigital/dotnetcore-development:${PARENT_VERSION} AS development
ARG PARENT_VERSION

# Label the development image with the parent image it extends.
LABEL uk.gov.defra.parent-image=defradigital/dotnetcore-development:${PARENT_VERSION}

# NUGET_SOURCE is an optional non-secret package source (e.g. an internal feed mirror); when unset, the restore
# sources configured in the build environment are used.
ARG NUGET_SOURCE

# Restore from the project file first, so the restore layer is cached until dependencies change.
COPY --chown=dotnet:dotnet BAQU/*.csproj ./BAQU/
RUN if [ -n "$NUGET_SOURCE" ]; then \
        dotnet restore ./BAQU/BAQU.csproj --source "$NUGET_SOURCE"; \
    else \
        dotnet restore ./BAQU/BAQU.csproj; \
    fi

# Copy in the app source and publish.
COPY --chown=dotnet:dotnet BAQU/ ./BAQU/
RUN dotnet publish ./BAQU/BAQU.csproj --no-restore -c Release -o /home/dotnet/out -p:UseAppHost=false

# Production stage: run-to-completion job image, no web listener or exposed port.
FROM defradigital/dotnetcore:${PARENT_VERSION} AS production
ARG PARENT_VERSION
ARG BUILD_VERSION=local
ARG VCS_REF=unknown
ARG BUILD_DATE=unknown

# Label the production image with the parent image it extends and build provenance.
LABEL uk.gov.defra.parent-image=defradigital/dotnetcore:${PARENT_VERSION} \
      org.opencontainers.image.title="baqu" \
      org.opencontainers.image.version="$BUILD_VERSION" \
      org.opencontainers.image.revision="$VCS_REF" \
      org.opencontainers.image.created="$BUILD_DATE"

# Microsoft.Data.SqlClient does not support invariant globalization, which the parent image enables by
# default, so ICU is installed and invariant mode is switched off. Options:TimeZoneId (e.g. Europe/London)
# is resolved via TimeZoneInfo.FindSystemTimeZoneById at startup for business-date calculation; Alpine does
# not ship tzdata by default.
ENV DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=false

# Switch to root temporarily to install ICU and time-zone data and lock down file permissions.
USER root

RUN apk add --no-cache icu-libs icu-data-full tzdata

# Copy the compiled app from the development build stage, assigning root ownership to
# prevent modification by other users.
COPY --from=development --chown=root:root /home/dotnet/out/ ./

# Remove write permissions, then drop back to the unprivileged user.
RUN chmod -R a-w /home/dotnet
USER dotnet

# Run-to-completion batch job: it takes no arguments and the command line is ignored.
ENTRYPOINT ["dotnet", "BAQU.dll"]
