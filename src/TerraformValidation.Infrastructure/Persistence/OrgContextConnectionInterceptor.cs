using System.Data;
using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging;
using TerraformValidation.Application.Interfaces;

namespace TerraformValidation.Infrastructure.Persistence;

/// <summary>
/// Pushes the ambient organization context onto every database connection as the
/// <c>app.current_org</c> session setting that the Row-Level-Security policies read
/// (Requirement 10.1), and clears it again before the connection returns to the pool so the value
/// cannot leak to the next user of that pooled connection (Requirement 10.2).
/// <para>
/// The org is always passed as a bound parameter to <c>set_config</c> — never string-interpolated —
/// so a hostile claim value cannot alter the statement.
/// </para>
/// <para>
/// When no org is resolvable the setting is written as the empty string. The RLS policies use
/// <c>NULLIF(current_setting('app.current_org', true), '')::uuid</c>, so an empty value matches no
/// rows: the fail-closed default required by Requirement 10.4.
/// </para>
/// <para>
/// EF Core has no "connection releasing" hook; <see cref="ConnectionClosing"/> /
/// <see cref="ConnectionClosingAsync"/> are that point — they run while the connection is still
/// open, immediately before it is closed and handed back to the Npgsql pool.
/// </para>
/// </summary>
public sealed class OrgContextConnectionInterceptor : DbConnectionInterceptor
{
    /// <summary>The PostgreSQL session setting the RLS policies read.</summary>
    internal const string OrgSettingName = "app.current_org";

    /// <summary>
    /// Parameterized so the org value can never be interpolated into SQL. <c>is_local = false</c>
    /// keeps the setting for the whole session rather than only the current transaction, so it also
    /// applies to statements executed outside an explicit transaction.
    /// </summary>
    internal const string SetOrgSql = "SELECT set_config('app.current_org', @org, false)";

    internal const string OrgParameterName = "org";

    /// <summary>Value written when there is no ambient org: matches no rows under RLS.</summary>
    internal const string NoOrgValue = "";

    private readonly IOrgContextAccessor _orgContextAccessor;
    private readonly ILogger<OrgContextConnectionInterceptor>? _logger;

    public OrgContextConnectionInterceptor(
        IOrgContextAccessor orgContextAccessor,
        ILogger<OrgContextConnectionInterceptor>? logger = null)
    {
        _orgContextAccessor = orgContextAccessor
            ?? throw new ArgumentNullException(nameof(orgContextAccessor));
        _logger = logger;
    }

    /// <inheritdoc />
    public override void ConnectionOpened(DbConnection connection, ConnectionEndEventData eventData)
    {
        // Not swallowed: a connection whose org context could not be applied must not be used for
        // org-scoped work, because a stale value from an earlier lease could still be in effect.
        ApplyOrgSetting(connection, CurrentOrgValue());
        base.ConnectionOpened(connection, eventData);
    }

    /// <inheritdoc />
    public override async Task ConnectionOpenedAsync(
        DbConnection connection,
        ConnectionEndEventData eventData,
        CancellationToken cancellationToken = default)
    {
        await ApplyOrgSettingAsync(connection, CurrentOrgValue(), cancellationToken)
            .ConfigureAwait(false);
        await base.ConnectionOpenedAsync(connection, eventData, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <inheritdoc />
    public override InterceptionResult ConnectionClosing(
        DbConnection connection,
        ConnectionEventData eventData,
        InterceptionResult result)
    {
        // Reset failures are logged but never thrown: closing a connection must not surface a new
        // exception (it can run while an earlier one is unwinding). Npgsql's own DISCARD ALL on
        // pool return is the backstop for the reset itself.
        try
        {
            ApplyOrgSetting(connection, NoOrgValue);
        }
        catch (Exception ex)
        {
            LogResetFailure(ex);
        }

        return base.ConnectionClosing(connection, eventData, result);
    }

    /// <inheritdoc />
    public override async ValueTask<InterceptionResult> ConnectionClosingAsync(
        DbConnection connection,
        ConnectionEventData eventData,
        InterceptionResult result)
    {
        try
        {
            await ApplyOrgSettingAsync(connection, NoOrgValue, CancellationToken.None)
                .ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            LogResetFailure(ex);
        }

        return await base.ConnectionClosingAsync(connection, eventData, result).ConfigureAwait(false);
    }

    /// <summary>The org to write, or the empty string when no org is in scope.</summary>
    private string CurrentOrgValue()
    {
        var org = _orgContextAccessor.CurrentOrg;
        return org is null || org.Value == Guid.Empty ? NoOrgValue : org.Value.ToString();
    }

    private void ApplyOrgSetting(DbConnection connection, string orgValue)
    {
        if (connection.State != ConnectionState.Open)
        {
            // Nothing to configure (and nothing stale to clear) on a connection that is not open.
            return;
        }

        using var command = CreateSetOrgCommand(connection, orgValue);
        command.ExecuteNonQuery();
    }

    private async Task ApplyOrgSettingAsync(
        DbConnection connection,
        string orgValue,
        CancellationToken cancellationToken)
    {
        if (connection.State != ConnectionState.Open)
        {
            return;
        }

        var command = CreateSetOrgCommand(connection, orgValue);
        await using (command.ConfigureAwait(false))
        {
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Builds the parameterized <c>set_config</c> command. The parameter is created by the
    /// provider's own factory, so on Npgsql it is an <c>NpgsqlParameter</c>.
    /// </summary>
    internal static DbCommand CreateSetOrgCommand(DbConnection connection, string orgValue)
    {
        var command = connection.CreateCommand();
        try
        {
            command.CommandText = SetOrgSql;

            var parameter = command.CreateParameter();
            parameter.ParameterName = OrgParameterName;
            parameter.DbType = DbType.String;
            parameter.Value = orgValue;
            command.Parameters.Add(parameter);

            return command;
        }
        catch
        {
            command.Dispose();
            throw;
        }
    }

    private void LogResetFailure(Exception ex) =>
        _logger?.LogError(
            ex,
            "Failed to reset {Setting} before returning the connection to the pool; relying on the pool reset to clear it.",
            OrgSettingName);
}
