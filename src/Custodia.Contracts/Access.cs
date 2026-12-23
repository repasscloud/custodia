namespace Custodia.Contracts;

public sealed record SignInRequest(string UserName, string Password, string DeviceName);
public sealed record SignInResponse(string Token, DateTimeOffset ExpiresAt, CurrentUser User);
public sealed record CurrentUser(Guid Id, string UserName, string DisplayName, string Role,
    IReadOnlyList<string> Permissions, Guid? DepartmentScopeId);
public sealed record ChangePasswordRequest(string CurrentPassword, string NewPassword);

public sealed record UserDto(Guid Id, int Version, string UserName, string DisplayName, Guid RoleId, string RoleName,
    Guid? DepartmentScopeId, bool IsActive, bool IsLocked);
public sealed record CreateUserRequest(string UserName, string DisplayName, string Password, Guid RoleId, Guid? DepartmentScopeId);
public sealed record UpdateUserRequest(string DisplayName, Guid RoleId, Guid? DepartmentScopeId, bool IsActive);
public sealed record ResetPasswordRequest(string NewPassword);
public sealed record RoleDto(Guid Id, int Version, string Name, bool IsBuiltIn, IReadOnlyList<string> Permissions);

public sealed record Capabilities(string ServerVersion, int BuildNumber, int MinimumClientBuild,
    IReadOnlyList<string> SupportedApiVersions);
