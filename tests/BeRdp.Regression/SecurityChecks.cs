/// <summary>Security rules added after the 1.8.0 review. Every check maps to one rule in docs/SECURITY-REVIEW.md.</summary>
static class SecurityChecks
{
    public static Task RunAsync(Action<bool, string> check)
    {
        check(BCrypt.Net.BCrypt.Verify("Upgrade-test-1.8.0", "$2a$11$euwsemyk6GCJwX4iZti7i.gwr1klUAOtk9COX3Q7OUhHKMyL9oHcG"),
            "Local passwords hashed by BeRDP 1.8.0 still verify after the BCrypt update");
        return Task.CompletedTask;
    }
}
