using FluentValidation;
using Khyout.Application.Abstractions;
using Khyout.Application.Common.Cqrs;

namespace Khyout.Application.Features.Auth;

/// <summary>Revokes the refresh token behind the caller's session. Unknown tokens are ignored.</summary>
public sealed record LogoutCommand(string RefreshToken) : ICommand<Unit>;

public sealed class LogoutCommandValidator : AbstractValidator<LogoutCommand>
{
    public LogoutCommandValidator()
    {
        RuleFor(c => c.RefreshToken).NotEmpty();
    }
}

public sealed class LogoutCommandHandler(ITokenService tokens)
    : ICommandHandler<LogoutCommand, Unit>
{
    public async Task<Unit> Handle(LogoutCommand command, CancellationToken cancellationToken)
    {
        await tokens.RevokeAsync(command.RefreshToken, cancellationToken);
        return Unit.Value;
    }
}
