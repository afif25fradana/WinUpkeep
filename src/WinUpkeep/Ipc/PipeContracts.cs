namespace WinUpkeep.Ipc;

using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using WinUpkeep.Core.Models;

public static class IpcProtocolDefaults
{
    public const int ProtocolVersion = 1;
    public const int MaxFrameBytes = 1_048_576;
    public const int MaxBatchTargets = 512;

    public static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(15);
    public static readonly TimeSpan HandshakeTimeout = TimeSpan.FromSeconds(15);

    public static readonly Regex PipeNameRegex = new(
        @"^WinUpkeep-[0-9a-fA-F]{32}\z",
        RegexOptions.Compiled);

    public static readonly Regex AuthTokenRegex = new(
        @"^[A-Za-z0-9_\-]{32,256}\z",
        RegexOptions.Compiled);
}

public sealed record BatchPackageTarget(
    string Id,
    string Name = "",
    string InstalledVersion = "",
    string AvailableVersion = "",
    string? SourceName = null);

[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(AuthMessage), "auth")]
[JsonDerivedType(typeof(RunBatchMessage), "runBatch")]
[JsonDerivedType(typeof(CancelRequestMessage), "cancelRequest")]
[JsonDerivedType(typeof(LogEventMessage), "logEvent")]
[JsonDerivedType(typeof(StatusUpdateMessage), "statusUpdate")]
[JsonDerivedType(typeof(BatchResultMessage), "batchResult")]
public abstract record IpcMessage;

public sealed record AuthMessage(
    int ProtocolVersion,
    string Token) : IpcMessage;

public sealed record RunBatchMessage(
    IReadOnlyList<BatchPackageTarget> Targets) : IpcMessage;

public sealed record CancelRequestMessage() : IpcMessage;

public sealed record LogEventMessage(
    DateTime TimestampUtc,
    string PackageId,
    string Message,
    bool IsError = false) : IpcMessage;

public sealed record StatusUpdateMessage(
    string PackageId,
    PackageStatus Status,
    int? ExitCode = null,
    string? ErrorMessage = null) : IpcMessage;

public sealed record BatchResultMessage(
    IReadOnlyDictionary<string, UpgradeResult> Results,
    bool WasCancelled = false,
    string? FatalError = null) : IpcMessage;

public static class PipeContracts
{
    public static JsonSerializerOptions SerializerOptions { get; } = CreateSerializerOptions();

    private static JsonSerializerOptions CreateSerializerOptions()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            AllowOutOfOrderMetadataProperties = true,
            AllowDuplicateProperties = false,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
            NumberHandling = JsonNumberHandling.Strict,
            RespectNullableAnnotations = true,
            RespectRequiredConstructorParameters = true
        };
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false));
        options.MakeReadOnly(populateMissingResolver: true);
        return options;
    }

    public static void Validate(IpcMessage? message)
    {
        switch (message)
        {
            case null:
                throw new InvalidDataException("IPC message cannot be null.");

            case AuthMessage auth:
                if (auth.ProtocolVersion != IpcProtocolDefaults.ProtocolVersion)
                {
                    throw new InvalidDataException($"Unsupported IPC protocol version '{auth.ProtocolVersion}'.");
                }

                if (string.IsNullOrEmpty(auth.Token) || !IpcProtocolDefaults.AuthTokenRegex.IsMatch(auth.Token))
                {
                    throw new InvalidDataException("IPC authentication token has invalid format.");
                }

                break;

            case RunBatchMessage batch:
                if (batch.Targets is null || batch.Targets.Count == 0 || batch.Targets.Count > IpcProtocolDefaults.MaxBatchTargets)
                {
                    throw new InvalidDataException($"Batch targets count must be between 1 and {IpcProtocolDefaults.MaxBatchTargets}.");
                }

                foreach (var target in batch.Targets)
                {
                    if (target is null || string.IsNullOrWhiteSpace(target.Id))
                    {
                        throw new InvalidDataException("Batch target cannot be null and must have a non-empty ID.");
                    }
                }

                break;

            case CancelRequestMessage:
                break;

            case LogEventMessage log:
                if (log.PackageId is null || log.Message is null)
                {
                    throw new InvalidDataException("Log event packageId and message cannot be null.");
                }

                break;

            case StatusUpdateMessage status:
                if (string.IsNullOrWhiteSpace(status.PackageId))
                {
                    throw new InvalidDataException("Status update packageId cannot be empty.");
                }

                if (!Enum.IsDefined(status.Status))
                {
                    throw new InvalidDataException($"Invalid package status '{status.Status}'.");
                }

                break;

            case BatchResultMessage result:
                if (result.Results is null)
                {
                    throw new InvalidDataException("Batch result dictionary cannot be null.");
                }

                foreach (var (id, upgradeResult) in result.Results)
                {
                    if (string.IsNullOrWhiteSpace(id) || upgradeResult is null || !Enum.IsDefined(upgradeResult.Status))
                    {
                        throw new InvalidDataException("Batch result entries cannot be null and must have valid statuses.");
                    }
                }

                break;

            default:
                throw new InvalidDataException($"Unsupported IPC message type '{message.GetType().Name}'.");
        }
    }
}
