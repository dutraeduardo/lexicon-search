using FluentValidation;
using Lexicon.Application.Abstractions;
using Lexicon.Application.Common.Models;
using MediatR;

namespace Lexicon.Application.Commands.UpdateWatchedFolders;

public sealed record UpdateWatchedFoldersCommand(IReadOnlyList<string> Folders) : IRequest<WatchedFoldersSnapshot>;

public sealed class UpdateWatchedFoldersCommandValidator : AbstractValidator<UpdateWatchedFoldersCommand>
{
    private static readonly HashSet<string> ForbiddenSystemRoots = new(StringComparer.OrdinalIgnoreCase)
    {
        "/", "/etc", "/proc", "/sys", "/dev", "/boot", "/root", "/bin", "/sbin", "/usr", "/lib", "/lib64", "/var/run"
    };

    public UpdateWatchedFoldersCommandValidator()
    {
        RuleFor(x => x.Folders)
            .NotNull()
            .Must(f => f.Count <= 32)
            .WithMessage("At most 32 watched folders can be configured.");

        RuleForEach(x => x.Folders).ChildRules(folder =>
        {
            folder.RuleFor(p => p)
                .NotEmpty()
                .MaximumLength(1024)
                .Must(p => !p.Any(char.IsControl))
                .WithMessage("Folder path must not contain control characters.")
                .Must(IsSafeDirectoryCandidate)
                .WithMessage("Folder path must be an absolute, existing, non-system directory.");
        });
    }

    private static bool IsSafeDirectoryCandidate(string rawPath)
    {
        var trimmed = rawPath.Trim();
        if (!Path.IsPathFullyQualified(trimmed))
        {
            return false;
        }

        string full;
        try
        {
            full = Path.GetFullPath(trimmed).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (string.IsNullOrEmpty(full))
            {
                full = Path.DirectorySeparatorChar.ToString();
            }
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }

        if (ForbiddenSystemRoots.Contains(full))
        {
            return false;
        }

        return Directory.Exists(full);
    }
}

public sealed class UpdateWatchedFoldersCommandHandler : IRequestHandler<UpdateWatchedFoldersCommand, WatchedFoldersSnapshot>
{
    private readonly IWatchedFoldersStore _watchedFolders;
    private readonly ISearchIndexPort _indexPort;
    private readonly IReindexCoordinator _coordinator;

    public UpdateWatchedFoldersCommandHandler(
        IWatchedFoldersStore watchedFolders,
        ISearchIndexPort indexPort,
        IReindexCoordinator coordinator)
    {
        _watchedFolders = watchedFolders;
        _indexPort = indexPort;
        _coordinator = coordinator;
    }

    public async Task<WatchedFoldersSnapshot> Handle(UpdateWatchedFoldersCommand request, CancellationToken cancellationToken)
    {
        var normalized = request.Folders
            .Where(f => !string.IsNullOrWhiteSpace(f))
            .Select(f => Path.GetFullPath(f.Trim()))
            .Distinct(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal)
            .ToArray();

        var snapshot = await _watchedFolders.UpdateFoldersAsync(normalized, cancellationToken).ConfigureAwait(false);

        if (normalized.Length > 0)
        {
            await _coordinator.EnterAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                _indexPort.ReindexConfiguredFolders(normalized, cancellationToken);
                _indexPort.PersistIfConfigured();
            }
            finally
            {
                _coordinator.Release();
            }
        }

        return snapshot;
    }
}
