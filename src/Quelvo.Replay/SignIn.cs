using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Quelvo.Recording;

namespace Quelvo.Replay;

/// <summary>A test account replay signs in with (ADR 0038). <see cref="UserKey"/> is what the recorder writes for it.</summary>
public sealed record SignInUser(string UserName, string Password, string UserKey)
{
    // Never print the password, even in a debugger or a test failure.
    public override string ToString() => $"SignInUser {{ UserName = {UserName}, UserKey = {UserKey} }}";
}

/// <summary>
/// One sign-in on one target (ADR 0038). <paramref name="ExchangeId"/> is the recorded login POST when
/// <paramref name="Recorded"/>, otherwise the recorded request the scripted sign-in was made before.
/// <paramref name="StatusCode"/> is 0 when the target gave no response, and <paramref name="Error"/> says why.
/// </summary>
public sealed record SignInAttempt(
    string Target, string UserName, string ExchangeId, bool Recorded, int StatusCode, bool Succeeded, string? Error = null);

/// <summary>
/// How replay signs in to an app, and as whom (ADR 0038): the login form, and a test account for each recorded user it
/// should sign in. Passwords and the recorder's hash key come from environment variables, never from the file.
/// </summary>
public sealed class SignInProfile
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    private readonly Dictionary<string, SignInUser> byKey;

    public SignInProfile(
        string loginPath,
        string userNameField,
        string passwordField,
        IReadOnlyDictionary<string, string> extraFields,
        IReadOnlyList<SignInUser> users)
    {
        if (!loginPath.StartsWith('/'))
        {
            throw new InvalidDataException($"loginPath must start with '/': {loginPath}");
        }

        LoginPath = loginPath;
        UserNameField = userNameField;
        PasswordField = passwordField;
        ExtraFields = extraFields;
        Users = users;
        byKey = new Dictionary<string, SignInUser>(StringComparer.Ordinal);
        foreach (var user in users)
        {
            if (!byKey.TryAdd(user.UserKey, user))
            {
                throw new InvalidDataException($"The user {user.UserName} is listed twice.");
            }
        }
    }

    /// <summary>The path the sign-in form is fetched from and posted to, without a query.</summary>
    public string LoginPath { get; }

    public string UserNameField { get; }

    public string PasswordField { get; }

    /// <summary>Fields added to a scripted sign-in's form, such as a submit button or "remember me".</summary>
    public IReadOnlyDictionary<string, string> ExtraFields { get; }

    public IReadOnlyList<SignInUser> Users { get; }

    /// <summary>The test account for a recorded <see cref="RecordedExchange.UserKey"/>, or null.</summary>
    public SignInUser? ByKey(string? userKey) => userKey is null ? null : byKey.GetValueOrDefault(userKey);

    /// <summary>The test account with this user name, case ignored, or null.</summary>
    public SignInUser? ByName(string userName) =>
        Users.FirstOrDefault(u => string.Equals(u.UserName, userName, StringComparison.OrdinalIgnoreCase));

    /// <summary>True for a form POST to <see cref="LoginPath"/>, whatever its query.</summary>
    public bool IsLoginPost(RecordedRequest request)
    {
        if (!string.Equals(request.Method, "POST", StringComparison.OrdinalIgnoreCase) || request.Body is null)
        {
            return false;
        }

        var path = request.PathAndQuery;
        var query = path.IndexOf('?');
        if (query >= 0)
        {
            path = path[..query];
        }

        return string.Equals(path.TrimEnd('/'), LoginPath.TrimEnd('/'), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The recorder's user key (ADR 0023): HMAC-SHA256 of the UTF-8 user name under the UTF-8 hash key, as lowercase hex.
    /// </summary>
    public static string UserKey(string hashKey, string userName) =>
        Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(hashKey), Encoding.UTF8.GetBytes(userName)));

    /// <summary>Reads a sign-in file, taking the hash key and passwords from the process environment.</summary>
    /// <exception cref="InvalidDataException">The file is not a valid sign-in file, or a variable it names is not set.</exception>
    public static SignInProfile Load(string path, Func<string, string?>? environment = null)
    {
        string json;
        try
        {
            json = File.ReadAllText(path);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            throw new InvalidDataException($"Sign-in file not found: {path}", ex);
        }

        return Parse(json, environment ?? Environment.GetEnvironmentVariable, path);
    }

    /// <exception cref="InvalidDataException">The file is not a valid sign-in file, or a variable it names is not set.</exception>
    public static SignInProfile Parse(string json, Func<string, string?> environment, string source = "sign-in file")
    {
        SignInFile? file;
        try
        {
            file = JsonSerializer.Deserialize<SignInFile>(json, JsonOptions);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"{source} is not a valid sign-in file: {ex.Message}", ex);
        }

        if (file is null)
        {
            throw new InvalidDataException($"{source} is empty.");
        }

        var loginPath = Required(file.LoginPath, "loginPath", source);
        var userNameField = Required(file.UserNameField, "userNameField", source);
        var passwordField = Required(file.PasswordField, "passwordField", source);
        var hashKey = Variable(Required(file.HashKeyVariable, "hashKeyVariable", source), environment, source);
        if (hashKey.Length < 16)
        {
            // The recorder refuses a shorter key (ScrubPolicy.MinHashKeyLength), so this cannot be the one it used.
            throw new InvalidDataException($"{source}: the hash key in {file.HashKeyVariable} is shorter than 16 characters.");
        }

        if (file.Users is not { Count: > 0 })
        {
            throw new InvalidDataException($"{source} lists no users.");
        }

        var users = new List<SignInUser>();
        for (var i = 0; i < file.Users.Count; i++)
        {
            var entry = file.Users[i];
            var userName = Required(entry.UserName, $"users[{i}].userName", source);
            var password = Variable(Required(entry.PasswordVariable, $"users[{i}].passwordVariable", source), environment, source);
            users.Add(new SignInUser(userName, password, UserKey(hashKey, userName)));
        }

        return new SignInProfile(
            loginPath,
            userNameField,
            passwordField,
            file.ExtraFields ?? new Dictionary<string, string>(StringComparer.Ordinal),
            users);
    }

    private static string Required(string? value, string name, string source) =>
        string.IsNullOrWhiteSpace(value) ? throw new InvalidDataException($"{source} has no {name}.") : value;

    private static string Variable(string name, Func<string, string?> environment, string source) =>
        environment(name) is { Length: > 0 } value
            ? value
            : throw new InvalidDataException($"{source} names the environment variable {name}, which is not set.");

    private sealed class SignInFile
    {
        public string? LoginPath { get; set; }

        public string? UserNameField { get; set; }

        public string? PasswordField { get; set; }

        public Dictionary<string, string>? ExtraFields { get; set; }

        public string? HashKeyVariable { get; set; }

        public List<UserEntry>? Users { get; set; }
    }

    private sealed class UserEntry
    {
        public string? UserName { get; set; }

        public string? PasswordVariable { get; set; }
    }
}
