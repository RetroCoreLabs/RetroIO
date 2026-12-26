//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading.Tasks;
using RetroIO.Management.Contracts;

namespace RetroIO.Management.Client;

/// <summary>
/// Typed HTTP client for the RetroFS management API.
/// </summary>
/// <remarks>
/// Every call returns the API's own <see cref="ApiResponse{T}"/> envelope, or null when the
/// request could not be completed at all (host down, DNS failure, timeout, malformed body).
/// A failed call raises <see cref="RequestFailed"/> so the caller can log or show it. The client
/// writes nothing to the console itself: a library has no business deciding where a host
/// application's diagnostics go, and the previous version's Console.WriteLine calls were
/// invisible in a windowed app anyway.
/// </remarks>
public sealed class ManagementApiClient : IDisposable
{
    private readonly HttpClient _httpClient;

    /// <summary>
    /// True when this instance created the client and must therefore dispose it.
    /// </summary>
    private readonly bool _ownsHttpClient;

    /// <summary>
    /// Raised when a request fails. First argument is the operation name, second the exception.
    /// </summary>
    /// <remarks>
    /// Handlers run on whatever thread awaited the call, so marshal to the UI thread yourself
    /// before touching controls.
    /// </remarks>
    public event Action<string, Exception>? RequestFailed;

    /// <summary>
    /// Wraps an <see cref="HttpClient"/> supplied by the caller. This is the constructor to use
    /// with IHttpClientFactory, which owns the handler lifetime and the connection pool.
    /// </summary>
    /// <param name="httpClient">
    /// Client whose BaseAddress is already the API root.
    /// </param>
    public ManagementApiClient(HttpClient httpClient)
    {
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        _ownsHttpClient = false;
    }

    /// <summary>
    /// Builds an <see cref="HttpClient"/> of its own for the given API root. Convenient for a
    /// desktop app holding one long-lived client; prefer the IHttpClientFactory constructor in
    /// anything that creates clients repeatedly.
    /// </summary>
    /// <param name="baseUrl">
    /// Root address of the management API.
    /// </param>
    /// <param name="allowUntrustedCertificates">
    /// When true, ANY server certificate is accepted, expired and self-signed ones included.
    /// It exists for a development server using a self-signed certificate on localhost and it
    /// defaults to false. The previous client had this permanently on in every configuration,
    /// which silently disabled TLS validation in release builds as well.
    /// </param>
    public ManagementApiClient(string baseUrl = "https://localhost:5001", bool allowUntrustedCertificates = false)
    {
        if (string.IsNullOrWhiteSpace(baseUrl))
            throw new ArgumentException("Base URL is required.", nameof(baseUrl));

        // One handler, one client. The previous version built a client, threw it away and built a
        // second one, leaking the first along with its connection pool.
        HttpClientHandler handler = new HttpClientHandler();

        if (allowUntrustedCertificates)
        {
            handler.ServerCertificateCustomValidationCallback =
                (message, certificate, chain, errors) => true;
        }

        _httpClient = new HttpClient(handler) { BaseAddress = new Uri(baseUrl) };
        _ownsHttpClient = true;
    }

    // ============================ reachability ============================

    /// <summary>
    /// What a probe found at the configured address.
    /// </summary>
    public enum ProbeResult
    {
        /// <summary>
        /// Nothing answered: wrong address, or no server running there.
        /// </summary>
        NoServer = 0,

        /// <summary>
        /// Something answered, but it is not a RetroFS management API.
        /// </summary>
        NotRetroFs = 1,

        /// <summary>
        /// A RetroFS server answered and is asking for credentials.
        /// </summary>
        NeedsCredentials = 2,

        /// <summary>
        /// A RetroFS server answered and the current token is already accepted.
        /// </summary>
        Ready = 3,

        /// <summary>
        /// Answered, but the TLS certificate was refused.
        /// </summary>
        CertificateRejected = 4,

        /// <summary>
        /// A RetroFS server answered and the current token is a valid login, but that user has no right to manage the
        /// server (403). Signing in again as the same user does not help; an administrator must sign in.
        /// </summary>
        NoRight = 5
    }

    /// <summary>
    /// Checks whether a RetroFS management API is answering, without sending any credentials.
    /// </summary>
    /// <returns>
    /// What was found.
    /// </returns>
    /// <remarks>
    /// This exists so the UI can establish that there IS a server before asking anyone for a user
    /// name and password. Asking first and failing afterwards tells the user their password was
    /// wrong when the truth is that nothing was listening.
    ///
    /// A 401 is the good answer here: it proves a RetroFS API is there and that authentication is
    /// switched on. Anything that is not a recognisable RetroFS response is reported as NotRetroFs
    /// rather than as a missing server, because "something else owns this port" needs a different
    /// fix from "start the server".
    /// </remarks>
    public async Task<ProbeResult> ProbeAsync()
    {
        try
        {
            using HttpRequestMessage request =
                new HttpRequestMessage(HttpMethod.Get, "/api/v1/server/status");

            using HttpResponseMessage response = await _httpClient
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead)
                .ConfigureAwait(false);

            if (response.StatusCode == System.Net.HttpStatusCode.Unauthorized)
                return ProbeResult.NeedsCredentials;

            // C7 (Ronny, 2026-12-12): 403 is not "sign in": the token is a valid login whose user has no right here.
            if (response.StatusCode == System.Net.HttpStatusCode.Forbidden)
                return ProbeResult.NoRight;

            if (response.IsSuccessStatusCode)
            {
                // Confirm it really is our API and not some other service on the port.
                string body = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                return body.Contains("\"success\"", StringComparison.Ordinal)
                    ? ProbeResult.Ready
                    : ProbeResult.NotRetroFs;
            }

            return ProbeResult.NotRetroFs;
        }
        catch (HttpRequestException ex) when (ex.InnerException is System.Security.Authentication.AuthenticationException)
        {
            // The server is there; we just refused its certificate. Telling the user to start a
            // server would be wrong, and so would telling them their password failed.
            return ProbeResult.CertificateRejected;
        }
        catch (HttpRequestException)
        {
            return ProbeResult.NoServer;
        }
        catch (TaskCanceledException)
        {
            return ProbeResult.NoServer;
        }
    }

    // ============================ authentication ============================

    /// <summary>
    /// The bearer token in use, or null when not logged in.
    /// </summary>
    /// <remarks>
    /// Held so the SignalR client can be handed the same token: the hub requires the identical
    /// policy the REST endpoints do.
    /// </remarks>
    public string? AccessToken { get; private set; }

    /// <summary>
    /// True once <see cref="LoginAsync"/> has succeeded.
    /// </summary>
    public bool IsAuthenticated => !string.IsNullOrEmpty(AccessToken);

    /// <summary>
    /// Exchanges credentials for a bearer token and attaches it to every later request.
    /// </summary>
    /// <param name="username">
    /// RetroIDP user name.
    /// </param>
    /// <param name="password">
    /// Password.
    /// </param>
    /// <returns>
    /// The login envelope, or null when the server could not be reached. A wrong password comes
    /// back as an envelope with Success false, not as null.
    /// </returns>
    public async Task<ApiResponse<LoginResponse>?> LoginAsync(string username, string password)
    {
        ApiResponse<LoginResponse>? response = await SendAsync<LoginResponse>("login", async () =>
        {
            HttpResponseMessage message = await _httpClient
                .PostAsJsonAsync(ManagementAuth.LoginPath, new LoginRequest
                {
                    Username = username,
                    Password = password
                })
                .ConfigureAwait(false);

            // 401 still carries the envelope, so read the body either way rather than throwing on
            // the status: the caller wants "invalid username or password", not an exception.
            return await message.Content.ReadFromJsonAsync<ApiResponse<LoginResponse>>()
                .ConfigureAwait(false);
        });

        if (response is { Success: true, Data: not null })
        {
            SetAccessToken(response.Data.Token);
        }

        return response;
    }

    /// <summary>
    /// Attaches a token obtained elsewhere, or clears the current one when given null.
    /// </summary>
    /// <param name="token">
    /// Bearer token, or null to log out.
    /// </param>
    public void SetAccessToken(string? token)
    {
        AccessToken = token;

        _httpClient.DefaultRequestHeaders.Authorization =
            string.IsNullOrEmpty(token)
                ? null
                : new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
    }

    // ============================ plumbing ============================
    // One place that knows how a request can fail, instead of the same try/catch copied into
    // every one of the twenty-odd calls below.

    /// <summary>
    /// Runs one request and turns any transport failure into null plus a
    /// <see cref="RequestFailed"/> event.
    /// </summary>
    /// <typeparam name="T">
    /// Payload type inside the response envelope.
    /// </typeparam>
    /// <param name="operation">
    /// Name used in the failure event.
    /// </param>
    /// <param name="send">
    /// The request to run.
    /// </param>
    /// <returns>
    /// The response envelope, or null if the request could not be completed.
    /// </returns>
    private async Task<ApiResponse<T>?> SendAsync<T>(string operation, Func<Task<ApiResponse<T>?>> send)
    {
        try
        {
            return await send().ConfigureAwait(false);
        }
        catch (HttpRequestException ex)
        {
            RequestFailed?.Invoke(operation, Explain(ex));
            return null;
        }
        catch (TaskCanceledException ex)
        {
            // HttpClient reports its own timeout as a cancellation, not as a timeout.
            RequestFailed?.Invoke(operation, ex);
            return null;
        }
        catch (System.Text.Json.JsonException ex)
        {
            RequestFailed?.Invoke(operation, ex);
            return null;
        }
    }

    /// <summary>
    /// Gives a refused request its reason in words: 401 is no login, 403 is a login with no right.
    /// </summary>
    /// <remarks>
    /// C7 (Ronny, 2026-12-12). HttpClient's own text is "Response status code does not indicate success: 403
    /// (Forbidden).", which does not say what to do.
    /// </remarks>
    /// <param name="ex">
    /// The failure.
    /// </param>
    /// <returns>
    /// The same exception, or one with a plain message that keeps it as the inner exception.
    /// </returns>
    private static Exception Explain(HttpRequestException ex)
    {
        if (ex.StatusCode == System.Net.HttpStatusCode.Unauthorized)
        {
            return new HttpRequestException(
                "not logged in, or the login has run out (401): sign in again.", ex, ex.StatusCode);
        }

        if (ex.StatusCode == System.Net.HttpStatusCode.Forbidden)
        {
            return new HttpRequestException(
                "the user is logged in but has no right to do this (403): an administrator must do it.", ex, ex.StatusCode);
        }

        return ex;
    }

    /// <summary>
    /// Throws for a refused answer (401 or 403) with no envelope, so it is reported in words and not as an empty body
    /// that is not JSON.
    /// </summary>
    /// <param name="response">
    /// The answer.
    /// </param>
    /// <exception cref="HttpRequestException">
    /// Thrown for 401 and 403.
    /// </exception>
    private static void ThrowIfRefused(HttpResponseMessage response)
    {
        // A refusal that carries the server's own envelope (RightsController: "Only an administrator may change
        // rights.") is read as an envelope; its message says more than the status does.
        string? media = response.Content.Headers.ContentType?.MediaType;
        bool envelope = media != null && media.IndexOf("json", StringComparison.OrdinalIgnoreCase) >= 0;
        if (!envelope && (response.StatusCode == System.Net.HttpStatusCode.Unauthorized || response.StatusCode == System.Net.HttpStatusCode.Forbidden))
        {
            throw new HttpRequestException(response.ReasonPhrase, null, response.StatusCode);
        }
    }

    /// <summary>
    /// GET a JSON envelope.
    /// </summary>
    /// <typeparam name="T">
    /// Payload type.
    /// </typeparam>
    /// <param name="operation">
    /// Name used in the failure event.
    /// </param>
    /// <param name="url">
    /// Request URL, relative to the base address.
    /// </param>
    /// <returns>
    /// The response envelope, or null on failure.
    /// </returns>
    /// <remarks>
    /// A refusal that carries the server's own envelope (a 404 "The COSMOS file server is not running ...") comes back as
    /// that envelope, with Success false and the server's words, the same way POST and PUT read it. GetFromJsonAsync
    /// threw on every status that was not a success, so the caller got null and showed a guess of its own (found
    /// 2026-12-25 on RetroAdmin's "ND disk packs" page).
    /// </remarks>
    private Task<ApiResponse<T>?> GetAsync<T>(string operation, string url) =>
        SendAsync(operation, async () =>
        {
            HttpResponseMessage response = await _httpClient.GetAsync(url).ConfigureAwait(false);
            ThrowIfRefused(response);

            // A failure with no envelope (a route that does not exist, a crash page) is reported by its status, as
            // GetFromJsonAsync did, and not as a body that is not JSON.
            string? media = response.Content.Headers.ContentType?.MediaType;
            bool envelope = media != null && media.IndexOf("json", StringComparison.OrdinalIgnoreCase) >= 0;
            if (!response.IsSuccessStatusCode && !envelope)
            {
                throw new HttpRequestException(
                    "Response status code does not indicate success: " + (int)response.StatusCode + " (" + response.ReasonPhrase + ").",
                    null,
                    response.StatusCode);
            }

            return await response.Content.ReadFromJsonAsync<ApiResponse<T>>().ConfigureAwait(false);
        });

    /// <summary>
    /// POST a body and read back a JSON envelope.
    /// </summary>
    /// <typeparam name="TBody">
    /// Request body type.
    /// </typeparam>
    /// <typeparam name="T">
    /// Payload type.
    /// </typeparam>
    /// <param name="operation">
    /// Name used in the failure event.
    /// </param>
    /// <param name="url">
    /// Request URL, relative to the base address.
    /// </param>
    /// <param name="body">
    /// Body to serialise.
    /// </param>
    /// <returns>
    /// The response envelope, or null on failure.
    /// </returns>
    private Task<ApiResponse<T>?> PostAsync<TBody, T>(string operation, string url, TBody body) =>
        SendAsync(operation, async () =>
        {
            HttpResponseMessage response = await _httpClient.PostAsJsonAsync(url, body).ConfigureAwait(false);
            ThrowIfRefused(response);
            return await response.Content.ReadFromJsonAsync<ApiResponse<T>>().ConfigureAwait(false);
        });

    /// <summary>
    /// POST with no body and read back a JSON envelope.
    /// </summary>
    /// <typeparam name="T">
    /// Payload type.
    /// </typeparam>
    /// <param name="operation">
    /// Name used in the failure event.
    /// </param>
    /// <param name="url">
    /// Request URL, relative to the base address.
    /// </param>
    /// <returns>
    /// The response envelope, or null on failure.
    /// </returns>
    private Task<ApiResponse<T>?> PostAsync<T>(string operation, string url) =>
        SendAsync(operation, async () =>
        {
            HttpResponseMessage response = await _httpClient.PostAsync(url, null).ConfigureAwait(false);
            ThrowIfRefused(response);
            return await response.Content.ReadFromJsonAsync<ApiResponse<T>>().ConfigureAwait(false);
        });

    /// <summary>
    /// PUT a body and read back a JSON envelope.
    /// </summary>
    /// <typeparam name="TBody">
    /// Request body type.
    /// </typeparam>
    /// <typeparam name="T">
    /// Payload type.
    /// </typeparam>
    /// <param name="operation">
    /// Name used in the failure event.
    /// </param>
    /// <param name="url">
    /// Request URL, relative to the base address.
    /// </param>
    /// <param name="body">
    /// Body to serialise.
    /// </param>
    /// <returns>
    /// The response envelope, or null on failure.
    /// </returns>
    private Task<ApiResponse<T>?> PutAsync<TBody, T>(string operation, string url, TBody body) =>
        SendAsync(operation, async () =>
        {
            HttpResponseMessage response = await _httpClient.PutAsJsonAsync(url, body).ConfigureAwait(false);
            ThrowIfRefused(response);
            return await response.Content.ReadFromJsonAsync<ApiResponse<T>>().ConfigureAwait(false);
        });

    /// <summary>
    /// DELETE and read back a JSON envelope.
    /// </summary>
    /// <typeparam name="T">
    /// Payload type.
    /// </typeparam>
    /// <param name="operation">
    /// Name used in the failure event.
    /// </param>
    /// <param name="url">
    /// Request URL, relative to the base address.
    /// </param>
    /// <returns>
    /// The response envelope, or null on failure.
    /// </returns>
    private Task<ApiResponse<T>?> DeleteAsync<T>(string operation, string url) =>
        SendAsync(operation, async () =>
        {
            HttpResponseMessage response = await _httpClient.DeleteAsync(url).ConfigureAwait(false);
            ThrowIfRefused(response);
            return await response.Content.ReadFromJsonAsync<ApiResponse<T>>().ConfigureAwait(false);
        });

    // ============================ server ============================

    /// <summary>
    /// Gets the server's run state.
    /// </summary>
    /// <returns>
    /// Status envelope, or null on failure.
    /// </returns>
    public Task<ApiResponse<ServerStatusResponse>?> GetServerStatusAsync() =>
        GetAsync<ServerStatusResponse>("get server status", "/api/v1/server/status");

    /// <summary>
    /// Starts the protocol servers.
    /// </summary>
    /// <returns>
    /// Action envelope, or null on failure.
    /// </returns>
    public Task<ApiResponse<ServerActionResponse>?> StartServerAsync() =>
        PostAsync<ServerActionResponse>("start server", "/api/v1/server/start");

    /// <summary>
    /// Stops the protocol servers.
    /// </summary>
    /// <returns>
    /// Action envelope, or null on failure.
    /// </returns>
    public Task<ApiResponse<ServerActionResponse>?> StopServerAsync() =>
        PostAsync<ServerActionResponse>("stop server", "/api/v1/server/stop");

    /// <summary>
    /// Lists the protocol servers hosted in RetroServer, each with its Enabled switch and whether it runs now.
    /// </summary>
    /// <returns>
    /// The list envelope, or null on failure.
    /// </returns>
    public Task<ApiResponse<List<ProtocolServerStateDto>>?> GetProtocolServersAsync() =>
        GetAsync<List<ProtocolServerStateDto>>("get protocol servers", "/api/v1/server/protocols");

    /// <summary>
    /// Switches one protocol server on or off. Enabled is saved in its config file and the server is started or stopped
    /// at once, while RetroServer keeps running (as an exe or as a Windows service).
    /// </summary>
    /// <param name="name">
    /// The protocol's short name: tnfs, econet, drivewire, xmsghub, xmsgnode or dialup.
    /// </param>
    /// <param name="enabled">
    /// True to switch it on, false to switch it off.
    /// </param>
    /// <returns>
    /// The protocol's state after the change, or null on failure. A name that is not hosted gives a failed envelope.
    /// </returns>
    public Task<ApiResponse<ProtocolServerStateDto>?> SetProtocolEnabledAsync(string name, bool enabled) =>
        PutAsync<SetProtocolEnabledRequest, ProtocolServerStateDto>(
            "set protocol enabled",
            "/api/v1/server/protocols/" + Uri.EscapeDataString(name) + "/enabled",
            new SetProtocolEnabledRequest { Enabled = enabled });

    /// <summary>
    /// Stops one protocol server and starts it again, so it uses the settings saved since its last start. For
    /// administrators; RetroServer and its other servers keep running.
    /// </summary>
    /// <param name="name">
    /// The protocol's short name: tnfs, econet, drivewire, xmsghub, xmsgnode, dialup or x25switch.
    /// </param>
    /// <returns>
    /// The protocol's state after the restart, or null on failure. A server that is switched off, or that did not start
    /// again, gives a failed envelope with the reason.
    /// </returns>
    public Task<ApiResponse<ProtocolServerStateDto>?> RestartProtocolAsync(string name) =>
        PostAsync<ProtocolServerStateDto>(
            "restart protocol",
            "/api/v1/server/protocols/" + Uri.EscapeDataString(name) + "/restart");

    // ============================ users ============================

    /// <summary>
    /// Lists users.
    /// </summary>
    /// <returns>
    /// User list envelope, or null on failure.
    /// </returns>
    public Task<ApiResponse<UserListResponse>?> GetUsersAsync() =>
        GetAsync<UserListResponse>("get users", "/api/v1/users");

    /// <summary>
    /// Creates a user.
    /// </summary>
    /// <remarks>
    /// Besides the name, password and protocol switches, the request may set the Econet free space
    /// (bytes the user may save; empty gives 263,172), Econet low privilege (may not change the
    /// password or boot option) and Econet locked (the Econet file server refuses the login). The
    /// reply's user carries all three. It may also set a TNFS password (TnfsPassword) and the address
    /// ranges the user may log in to TNFS from (TnfsAllowedAddresses, CIDR such as 192.168.1.0/24, empty
    /// for every address). TNFS sends its password as plain text, so a TNFS login is checked only
    /// against that separate password, never the main one; a user without one cannot log in over TNFS
    /// by name. The TNFS password is never sent back: the reply says only TnfsPasswordSet.
    /// The Econet places can be set too: EconetHome (the folder the user starts in after an Econet
    /// login, an Acorn path such as $.ALICE), EconetLibrary (the folder searched for a program run
    /// by name, such as $.Library), EconetHomeDisc (the number of the disc the home folder is on)
    /// and EconetDiscs (the discs the user may see, one bit per disc number: 1 is only disc 0, 65535
    /// all discs). They are the same stored values the BBC commands *SETHOME, *SETLIB and *DISCMASK
    /// change, read at the user's next Econet login; an empty folder goes back to the default.
    /// </remarks>
    /// <param name="request">
    /// User to create.
    /// </param>
    /// <returns>
    /// Created user envelope, or null on failure.
    /// </returns>
    public Task<ApiResponse<UserDto>?> CreateUserAsync(CreateUserRequest request) =>
        PostAsync<CreateUserRequest, UserDto>("create user", "/api/v1/users", request);

    /// <summary>
    /// Deletes a user.
    /// </summary>
    /// <param name="userId">
    /// Identifier of the user to delete.
    /// </param>
    /// <returns>
    /// Empty envelope, or null on failure.
    /// </returns>
    public Task<ApiResponse<object>?> DeleteUserAsync(string userId) =>
        DeleteAsync<object>("delete user", $"/api/v1/users/{userId}");

    /// <summary>
    /// Gives a user a new name everywhere: in the user store, as the owner of every file and folder they own
    /// on every storage, and as the name of their own folder (users/OLD is moved to users/NEW, and the top
    /// folder OLD of each COSMOS folder pack to NEW). The old name is also changed in the user's saved Econet
    /// home and library paths, where it is a whole path element.
    /// </summary>
    /// <remarks>
    /// The owner of a file is stored as the user's name, so this is the only safe way to rename a user:
    /// changing the name in the store alone would leave the user owning nothing. The new name is refused
    /// when any user already has it, in any case. Each file is changed in one write, so each file is either
    /// changed or left as it was. Nothing stops at a problem: the answer's NotChanged lists every file,
    /// folder or storage that could not be changed, with the reason.
    /// </remarks>
    /// <param name="userId">
    /// Identifier of the user to rename.
    /// </param>
    /// <param name="newName">
    /// The new user name.
    /// </param>
    /// <returns>
    /// What was changed and what could not be, or null on failure (a taken name answers 409, an unknown
    /// user 404).
    /// </returns>
    public Task<ApiResponse<RenameUserResultDto>?> RenameUserAsync(string userId, string newName) =>
        PostAsync<RenameUserRequest, RenameUserResultDto>("rename user", "/api/v1/users/" + Uri.EscapeDataString(userId) + "/rename",
            new RenameUserRequest { NewName = newName });

    /// <summary>
    /// Sets a user's password.
    /// </summary>
    /// <param name="userId">
    /// Identifier of the user.
    /// </param>
    /// <param name="newPassword">
    /// Password to set.
    /// </param>
    /// <returns>
    /// Empty envelope, or null on failure.
    /// </returns>
    public Task<ApiResponse<object>?> ChangePasswordAsync(string userId, string newPassword) =>
        PutAsync<ChangePasswordRequest, object>("change password", $"/api/v1/users/{userId}/password",
            new ChangePasswordRequest { NewPassword = newPassword });

    /// <summary>
    /// Updates a user.
    /// </summary>
    /// <remarks>
    /// Fields left null keep their value. This includes the Econet free space (bytes the user may still
    /// save), Econet low privilege and Econet locked (login refused); the Econet file server reads
    /// them at the user's next login. NewTnfsPassword sets the separate TNFS password and
    /// ClearTnfsPassword removes it (not both at once); TnfsAllowedAddresses replaces the address ranges
    /// the user may log in to TNFS from (CIDR, an empty list for every address). The TNFS server reads
    /// them at the user's next TNFS login. The TNFS password is never sent back.
    /// The Econet places can be set too: EconetHome (the folder the user starts in after an Econet
    /// login, an Acorn path such as $.ALICE), EconetLibrary (the folder searched for a program run
    /// by name, such as $.Library), EconetHomeDisc (the number of the disc the home folder is on)
    /// and EconetDiscs (the discs the user may see, one bit per disc number: 1 is only disc 0, 65535
    /// all discs). They are the same stored values the BBC commands *SETHOME, *SETLIB and *DISCMASK
    /// change, read at the user's next Econet login; an empty folder goes back to the default.
    /// </remarks>
    /// <param name="userId">
    /// Identifier of the user.
    /// </param>
    /// <param name="request">
    /// Fields to update.
    /// </param>
    /// <returns>
    /// Updated user envelope, or null on failure.
    /// </returns>
    public Task<ApiResponse<UserDto>?> UpdateUserAsync(string userId, UpdateUserRequest request) =>
        PutAsync<UpdateUserRequest, UserDto>("update user", $"/api/v1/users/{userId}", request);

    // ============================ groups ============================

    /// <summary>
    /// Lists groups.
    /// </summary>
    /// <returns>
    /// Group list envelope, or null on failure.
    /// </returns>
    public Task<ApiResponse<GroupListResponse>?> GetGroupsAsync() =>
        GetAsync<GroupListResponse>("get groups", "/api/v1/groups");

    /// <summary>
    /// Creates a group.
    /// </summary>
    /// <param name="request">
    /// Group to create.
    /// </param>
    /// <returns>
    /// Created group envelope, or null on failure.
    /// </returns>
    public Task<ApiResponse<GroupDto>?> CreateGroupAsync(CreateGroupRequest request) =>
        PostAsync<CreateGroupRequest, GroupDto>("create group", "/api/v1/groups", request);

    /// <summary>
    /// Deletes a group.
    /// </summary>
    /// <param name="groupId">
    /// Identifier of the group to delete.
    /// </param>
    /// <returns>
    /// Empty envelope, or null on failure.
    /// </returns>
    public Task<ApiResponse<object>?> DeleteGroupAsync(string groupId) =>
        DeleteAsync<object>("delete group", $"/api/v1/groups/{groupId}");

    /// <summary>
    /// Sets which rights a group grants its members (a group only grants, never refuses).
    /// </summary>
    /// <param name="groupId">
    /// Identifier of the group.
    /// </param>
    /// <param name="request">
    /// The four grants.
    /// </param>
    /// <returns>
    /// The group as saved, or null on failure.
    /// </returns>
    public Task<ApiResponse<GroupDto>?> SetGroupRightsAsync(string groupId, GroupRightsRequest request) =>
        PutAsync<GroupRightsRequest, GroupDto>("set group rights", $"/api/v1/groups/{groupId}/rights", request);

    // ============================ firewall ============================

    /// <summary>
    /// Gets the firewall's settings and rules.
    /// </summary>
    /// <returns>
    /// Settings envelope, or null on failure.
    /// </returns>
    public Task<ApiResponse<FirewallConfigDto>?> GetFirewallConfigAsync() =>
        GetAsync<FirewallConfigDto>("get firewall settings", "/api/v1/firewall/config");

    /// <summary>
    /// Changes the firewall's settings (not the rules); the server writes them to firewall-config.json.
    /// </summary>
    /// <param name="request">
    /// The fields to change; null ones are left as they are.
    /// </param>
    /// <returns>
    /// The settings as they now are, or null on failure.
    /// </returns>
    public Task<ApiResponse<FirewallConfigDto>?> UpdateFirewallConfigAsync(UpdateFirewallConfigRequest request) =>
        PutAsync<UpdateFirewallConfigRequest, FirewallConfigDto>("update firewall settings",
            "/api/v1/firewall/config", request);

    /// <summary>
    /// Lists firewall rules.
    /// </summary>
    /// <returns>
    /// Rule list envelope, or null on failure.
    /// </returns>
    public Task<ApiResponse<FirewallRulesResponse>?> GetFirewallRulesAsync() =>
        GetAsync<FirewallRulesResponse>("get firewall rules", "/api/v1/firewall/rules");

    /// <summary>
    /// Creates a firewall rule.
    /// </summary>
    /// <param name="request">
    /// Rule to create.
    /// </param>
    /// <returns>
    /// Created rule envelope, or null on failure.
    /// </returns>
    public Task<ApiResponse<FirewallRuleDto>?> CreateFirewallRuleAsync(CreateFirewallRuleRequest request) =>
        PostAsync<CreateFirewallRuleRequest, FirewallRuleDto>("create firewall rule",
            "/api/v1/firewall/rules", request);

    /// <summary>
    /// Deletes a firewall rule.
    /// </summary>
    /// <param name="ruleId">
    /// Identifier of the rule to delete.
    /// </param>
    /// <returns>
    /// Empty envelope, or null on failure.
    /// </returns>
    public Task<ApiResponse<object>?> DeleteFirewallRuleAsync(string ruleId) =>
        DeleteAsync<object>("delete firewall rule", $"/api/v1/firewall/rules/{ruleId}");

    // ============================ monitoring ============================

    /// <summary>
    /// Gets TNFS traffic counters.
    /// </summary>
    /// <returns>
    /// Statistics envelope, or null on failure.
    /// </returns>
    public Task<ApiResponse<TnfsStatisticsResponse>?> GetTnfsStatisticsAsync() =>
        GetAsync<TnfsStatisticsResponse>("get TNFS statistics", "/api/v1/tnfs/statistics");

    /// <summary>
    /// Gets recent Econet commands and file transfers.
    /// </summary>
    /// <param name="count">
    /// How many of each to return.
    /// </param>
    /// <returns>
    /// Activity envelope, or null on failure.
    /// </returns>
    public Task<ApiResponse<EconetActivityResponse>?> GetEconetActivityAsync(int count = 30) =>
        GetAsync<EconetActivityResponse>("get Econet activity", $"/api/v1/econet/activity?count={count}");

    /// <summary>
    /// Gets Econet traffic counters.
    /// </summary>
    /// <returns>
    /// Statistics envelope, or null on failure.
    /// </returns>
    public Task<ApiResponse<EconetStatisticsResponse>?> GetEconetStatisticsAsync() =>
        GetAsync<EconetStatisticsResponse>("get Econet statistics", "/api/v1/econet/statistics");

    /// <summary>
    /// Gets the Econet sessions currently logged in.
    /// </summary>
    /// <returns>
    /// Sessions envelope, or null on failure.
    /// </returns>
    public Task<ApiResponse<EconetSessionsResponse>?> GetEconetSessionsAsync() =>
        GetAsync<EconetSessionsResponse>("get Econet sessions", "/api/v1/econet/sessions");

    /// <summary>
    /// Logs an Econet station, or every station where a user is logged on, off the Econet file
    /// server.
    /// </summary>
    /// <remarks>
    /// The station is ended as if its user had typed *BYE on the BBC Micro: its open files are
    /// closed and its session ends. The BBC is not told; its next request is answered "Who are
    /// you?" and the user must log in again. It is the same action as the BBC commands *FLOG and
    /// *LOGOFF a system user can type. Give either a station, written net.station such as 1.100,
    /// or a user name, not both. The list of who is logged on comes from
    /// <see cref="GetEconetSessionsAsync"/>.
    /// </remarks>
    /// <param name="request">
    /// The station (net.station) or the user name to log off.
    /// </param>
    /// <returns>
    /// The number of stations logged off (0 when the station or user was not logged on), or null
    /// on failure, including when neither or both are given or the Econet server is not running.
    /// </returns>
    public Task<ApiResponse<EconetLogOffResponse>?> LogOffEconetAsync(EconetLogOffRequest request) =>
        PostAsync<EconetLogOffRequest, EconetLogOffResponse>("log off Econet station", "/api/v1/econet/sessions/logoff", request);

    // ============================ XMSG Ethernet hub ============================

    /// <summary>
    /// Gets the COSMOS Ethernet hub's state and counters.
    /// </summary>
    /// <returns>
    /// Status envelope, or null on failure.
    /// </returns>
    public Task<ApiResponse<XmsgHubStatusResponse>?> GetXmsgHubStatusAsync() =>
        GetAsync<XmsgHubStatusResponse>("get XMSG hub status", "/api/v1/xmsghub/status");

    /// <summary>
    /// Gets the members joined to the hub.
    /// </summary>
    /// <returns>
    /// Members envelope, or null on failure.
    /// </returns>
    public Task<ApiResponse<XmsgHubMembersResponse>?> GetXmsgHubMembersAsync() =>
        GetAsync<XmsgHubMembersResponse>("get XMSG hub members", "/api/v1/xmsghub/members");

    /// <summary>
    /// Gets the parts of RetroServer that report metrics and a log (api/v1/telemetry/sources).
    /// </summary>
    /// <returns>
    /// The parts, or null on failure.
    /// </returns>
    public Task<ApiResponse<List<TelemetrySourceDto>>?> GetTelemetrySourcesAsync() =>
        GetAsync<List<TelemetrySourceDto>>("get telemetry sources", "/api/v1/telemetry/sources");

    /// <summary>
    /// Gets the metrics of one part, or of all parts.
    /// </summary>
    /// <param name="source">
    /// The part's name, for example <c>RetroIO.DialUp</c>; null for all parts.
    /// </param>
    /// <returns>
    /// The metric readings, or null on failure.
    /// </returns>
    public Task<ApiResponse<MetricsResponse>?> GetTelemetryMetricsAsync(string? source = null) =>
        GetAsync<MetricsResponse>("get metrics",
            source == null ? "/api/v1/telemetry/metrics" : "/api/v1/telemetry/metrics?source=" + Uri.EscapeDataString(source));

    /// <summary>
    /// Gets the log records of one part, or of all parts, after a sequence number.
    /// </summary>
    /// <param name="source">
    /// The part's name; null for all parts.
    /// </param>
    /// <param name="after">
    /// The last sequence number already held; 0 for all the records still kept.
    /// </param>
    /// <param name="limit">
    /// The most records to return.
    /// </param>
    /// <returns>
    /// The records, oldest first, or null on failure.
    /// </returns>
    public Task<ApiResponse<TelemetryLogResponse>?> GetTelemetryLogAsync(string? source = null, long after = 0, int limit = 1000) =>
        GetAsync<TelemetryLogResponse>("get telemetry log",
            "/api/v1/telemetry/log?after=" + after + "&limit=" + limit
            + (source == null ? string.Empty : "&source=" + Uri.EscapeDataString(source)));

    /// <summary>
    /// Gets the hub's log lines after a given line number.
    /// </summary>
    /// <param name="after">
    /// The last line number already held; 0 for all lines the hub still keeps.
    /// </param>
    /// <param name="limit">
    /// The most lines to return.
    /// </param>
    /// <returns>
    /// Log envelope, or null on failure.
    /// </returns>
    public Task<ApiResponse<XmsgHubLogResponse>?> GetXmsgHubLogAsync(long after = 0, int limit = 1000) =>
        GetAsync<XmsgHubLogResponse>("get XMSG hub log", $"/api/v1/xmsghub/log?after={after}&limit={limit}");

    /// <summary>
    /// Gets the frames the hub carried after a given frame number, with their bytes.
    /// </summary>
    /// <param name="after">
    /// The last frame number already held; 0 for all frames the hub still keeps.
    /// </param>
    /// <param name="limit">
    /// The most frames to return.
    /// </param>
    /// <param name="system">
    /// Only frames from or to this system number; 0 for all.
    /// </param>
    /// <returns>
    /// Frames envelope, or null on failure.
    /// </returns>
    public Task<ApiResponse<XmsgHubFramesResponse>?> GetXmsgHubFramesAsync(long after = 0, int limit = 500, int system = 0) =>
        GetAsync<XmsgHubFramesResponse>("get XMSG hub frames", $"/api/v1/xmsghub/frames?after={after}&limit={limit}&system={system}");

    /// <summary>
    /// Downloads the frames the hub still keeps as a pcap file.
    /// </summary>
    /// <param name="system">
    /// Only frames from or to this system number; 0 for all.
    /// </param>
    /// <returns>
    /// The file's bytes, or null when the request failed or the hub is not hosted.
    /// </returns>
    public async Task<byte[]?> DownloadXmsgHubPcapAsync(int system = 0)
    {
        try
        {
            using HttpResponseMessage response = await _httpClient
                .GetAsync($"/api/v1/xmsghub/frames.pcap?system={system}")
                .ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                RequestFailed?.Invoke(
                    "download XMSG hub frames",
                    new HttpRequestException($"The server answered {(int)response.StatusCode} {response.ReasonPhrase}."));
                return null;
            }

            return await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
        }
        catch (HttpRequestException ex)
        {
            RequestFailed?.Invoke("download XMSG hub frames", ex);
            return null;
        }
        catch (TaskCanceledException ex)
        {
            RequestFailed?.Invoke("download XMSG hub frames", ex);
            return null;
        }
    }

    /// <summary>
    /// Gets the hub settings saved on the server.
    /// </summary>
    /// <returns>
    /// Settings envelope, or null on failure.
    /// </returns>
    public Task<ApiResponse<XmsgHubSettingsDto>?> GetXmsgHubSettingsAsync() =>
        GetAsync<XmsgHubSettingsDto>("get XMSG hub settings", "/api/v1/xmsghub/settings");

    /// <summary>
    /// Saves the hub settings on the server. They take effect when the server is restarted.
    /// </summary>
    /// <param name="settings">
    /// Every setting.
    /// </param>
    /// <returns>
    /// The saved settings envelope, or null on failure.
    /// </returns>
    public Task<ApiResponse<XmsgHubSettingsDto>?> UpdateXmsgHubSettingsAsync(XmsgHubSettingsDto settings) =>
        PutAsync<XmsgHubSettingsDto, XmsgHubSettingsDto>("update XMSG hub settings", "/api/v1/xmsghub/settings", settings);

    /// <summary>
    /// Gets the X.25 switch settings (x25switch-config.json), with whether the switch runs and whether it needs a
    /// restart to use what is saved.
    /// </summary>
    /// <returns>
    /// Settings envelope, or null on failure.
    /// </returns>
    public Task<ApiResponse<X25SwitchSettingsDto>?> GetX25SwitchSettingsAsync() =>
        GetAsync<X25SwitchSettingsDto>("get X.25 switch settings", "/api/v1/x25switch/settings");

    /// <summary>
    /// Saves the X.25 switch settings. Enabled starts or stops the switch at once; the file name and listen address
    /// apply at the next start of the switch.
    /// </summary>
    /// <param name="settings">
    /// Every setting.
    /// </param>
    /// <returns>
    /// The saved settings envelope, or null on failure.
    /// </returns>
    public Task<ApiResponse<X25SwitchSettingsDto>?> UpdateX25SwitchSettingsAsync(X25SwitchSettingsDto settings) =>
        PutAsync<X25SwitchSettingsDto, X25SwitchSettingsDto>("update X.25 switch settings", "/api/v1/x25switch/settings", settings);

    /// <summary>
    /// Gets the description of the X.25 switch configuration file: every section and key, in plain words.
    /// </summary>
    /// <returns>
    /// Schema envelope, or null on failure.
    /// </returns>
    public Task<ApiResponse<X25ConfigSchemaDto>?> GetX25SwitchSchemaAsync() =>
        GetAsync<X25ConfigSchemaDto>("get X.25 switch file description", "/api/v1/x25switch/schema");

    /// <summary>
    /// Gets the sections and values of the X.25 switch configuration file. Passwords are not sent.
    /// </summary>
    /// <returns>
    /// Configuration envelope, or null on failure.
    /// </returns>
    public Task<ApiResponse<X25SwitchConfigDto>?> GetX25SwitchConfigAsync() =>
        GetAsync<X25SwitchConfigDto>("get X.25 switch configuration", "/api/v1/x25switch/config");

    /// <summary>
    /// Saves the X.25 switch configuration file. The server checks it with the switch's own reader first and keeps
    /// comments and unknown keys.
    /// </summary>
    /// <param name="config">
    /// Every section the file should hold.
    /// </param>
    /// <returns>
    /// The saved configuration envelope (or the refusal with its reason), or null on failure.
    /// </returns>
    public Task<ApiResponse<X25SwitchConfigDto>?> UpdateX25SwitchConfigAsync(X25SwitchConfigDto config) =>
        PutAsync<X25SwitchConfigDto, X25SwitchConfigDto>("update X.25 switch configuration", "/api/v1/x25switch/config", config);

    /// <summary>
    /// Restarts the X.25 switch alone, so it uses the saved settings and file. Calls that are up are cleared.
    /// </summary>
    /// <returns>
    /// The settings envelope after the restart, or null on failure.
    /// </returns>
    public Task<ApiResponse<X25SwitchSettingsDto>?> RestartX25SwitchAsync() =>
        PostAsync<X25SwitchSettingsDto>("restart X.25 switch", "/api/v1/x25switch/restart");

    /// <summary>
    /// Gets what the running X.25 switch is doing: ports, calls and log lines.
    /// </summary>
    /// <param name="logAfter">
    /// Only log lines numbered higher than this; 0 for every line kept.
    /// </param>
    /// <returns>
    /// Live envelope, or null on failure.
    /// </returns>
    public Task<ApiResponse<X25SwitchLiveDto>?> GetX25SwitchLiveAsync(long logAfter) =>
        GetAsync<X25SwitchLiveDto>("get X.25 switch live view",
            "/api/v1/x25switch/live?logAfter=" + logAfter.ToString(System.Globalization.CultureInfo.InvariantCulture));

    /// <summary>
    /// Gets the DriveWire settings saved on the server (drivewire-config.json).
    /// </summary>
    /// <returns>
    /// Settings envelope, or null on failure.
    /// </returns>
    public Task<ApiResponse<DriveWireSettingsDto>?> GetDriveWireSettingsAsync() =>
        GetAsync<DriveWireSettingsDto>("get DriveWire settings", "/api/v1/drivewire/settings");

    /// <summary>
    /// Saves the DriveWire settings on the server. They take effect when the server is restarted.
    /// </summary>
    /// <param name="settings">
    /// Every setting.
    /// </param>
    /// <returns>
    /// The saved settings envelope, or null on failure.
    /// </returns>
    public Task<ApiResponse<DriveWireSettingsDto>?> UpdateDriveWireSettingsAsync(DriveWireSettingsDto settings) =>
        PutAsync<DriveWireSettingsDto, DriveWireSettingsDto>("update DriveWire settings", "/api/v1/drivewire/settings", settings);

    /// <summary>
    /// Gets the dial-up settings saved on the server (dialup-config.json). They are what the dial-up service uses from its next start.
    /// </summary>
    /// <remarks>
    /// The dial-up service lets an old or emulated computer dial in with its virtual modem over TCP, log in with a
    /// RetroServer user name and password, and reach the internet over SLIP. The settings are: Enabled (off by default),
    /// Port (the TCP port to dial, default 6400), BindAddress (the address to listen on, default 127.0.0.1, this computer
    /// only), MaxCalls (the most callers at once, default 32), Network and PrefixLength (the network the callers get
    /// addresses from, default 10.42.0.0 and 24) and Greeting (the line above the login prompt). None of them is a
    /// secret. Which users may dial in, and a user's fixed address, are set on the user (AllowDialUp and DialUpAddress),
    /// not here. A change in the command line for the current run is not shown.
    /// </remarks>
    /// <returns>
    /// Settings envelope, or null on failure.
    /// </returns>
    public Task<ApiResponse<DialUpSettingsDto>?> GetDialUpSettingsAsync() =>
        GetAsync<DialUpSettingsDto>("get dial-up settings", "/api/v1/dialup/settings");

    /// <summary>
    /// Saves the dial-up settings on the server (dialup-config.json). They take effect when the server is restarted; calls that are up are not touched.
    /// </summary>
    /// <remarks>
    /// Every setting is written, so get the settings first, change what is wanted and send all of them back. Refused,
    /// with the reason in plain words and nothing saved: a Port outside 1 to 65535, a BindAddress that is not an IP
    /// address, MaxCalls below 1, a Network that is not four numbers of 0 to 255 joined by dots, and a PrefixLength
    /// outside 8 to 27. An empty Greeting is allowed. Only an administrator may call this, and a setting given on the
    /// server's command line still wins over the saved one for that run.
    /// </remarks>
    /// <param name="settings">
    /// Every setting.
    /// </param>
    /// <returns>
    /// The saved settings envelope, or null on failure.
    /// </returns>
    public Task<ApiResponse<DialUpSettingsDto>?> UpdateDialUpSettingsAsync(DialUpSettingsDto settings) =>
        PutAsync<DialUpSettingsDto, DialUpSettingsDto>("update dial-up settings", "/api/v1/dialup/settings", settings);

    /// <summary>
    /// Gets RetroServer's XMSG node settings (xmsgnode-config.json). The program token is never sent; only whether one is set.
    /// </summary>
    /// <remarks>
    /// The settings are what is stored, which is what the node uses from its next start. They include the links to the
    /// peer machine, three independent switches of which any number may be on at once: EthernetEnabled (the Ethernet
    /// setting, such as tcp:127.0.0.1:5010 for RetroServer's own hub), HdlcTcpEnabled (an HDLC line over TCP; HdlcTcpMode
    /// is tcp_client to connect to HdlcHost:HdlcPort, or tcp_server to wait on HdlcPort for the line to connect) and
    /// HdlcSerialEnabled (an HDLC line on SerialPort at SerialSpeed, 8N1). Every link that is on reaches the same peer
    /// machine, PeerSystemNumber: they are several paths to one machine. The node sends on one path at a time, the first
    /// that is up in the order Ethernet, HDLC over TCP, HDLC serial, and stays on it until it goes down; frames arriving
    /// on any path are taken; when the sending path goes down, frames still waiting for it move to the next path that is
    /// up. That order and failover are RetroIO's own rule, not measured on a real ND machine. With no link on, the node
    /// does not start.
    /// The frame log settings say whether the node records every raw frame it sends and receives on every link
    /// (FrameLogEnabled, off by default), the file (FrameLogPath; null means xmsg-frames.log in the node's state
    /// folder), the most bytes in one file (FrameLogMaxBytes, default 10485760) and how many old files are kept
    /// (FrameLogFiles, default 3). Each line of the file is the time in UTC, the link (ethernet, hdlc-tcp or
    /// hdlc-serial), the direction (sent or received), the length and the bytes in hex.
    /// </remarks>
    /// <returns>
    /// Settings envelope, or null on failure.
    /// </returns>
    public Task<ApiResponse<XmsgNodeSettingsDto>?> GetXmsgNodeSettingsAsync() =>
        GetAsync<XmsgNodeSettingsDto>("get XMSG node settings", "/api/v1/xmsgnode/settings");

    /// <summary>
    /// Saves RetroServer's XMSG node settings. They take effect when the server is restarted; the running node keeps
    /// the settings it started with until then.
    /// </summary>
    /// <remarks>
    /// Switch each link on or off on its own; any number may be on at once, all reaching the same peer machine
    /// (PeerSystemNumber) as several paths to it. EthernetEnabled uses the Ethernet setting. HdlcTcpEnabled uses
    /// HdlcTcpMode: tcp_client (with HdlcHost and HdlcPort) or tcp_server (with HdlcPort). HdlcSerialEnabled uses
    /// SerialPort and SerialSpeed (one of 9600, 19200, 38400, 57600, 115200, 230400, 460800, 921600; 8N1). HdlcLinks is a
    /// list of further HDLC lines over TCP, any number at once: "in MACHINE" (it dials in to HdlcPort) or
    /// "out MACHINE HOST:PORT" (the node dials it); a list that cannot be read, or that names a link security other than
    /// plain, is refused. The node sends
    /// on the first path that is up in the order Ethernet, HDLC over TCP, HDLC serial, stays on it until it goes down,
    /// takes frames from every path, and moves waiting frames to the next path that is up when the sending one goes
    /// down (RetroIO's own rule, not measured on a real ND machine). A node switched on with no link on is refused,
    /// because it would not start. The node's own SystemNumber is needed either way; PeerSystemNumber is not (0 for none: the machines are learned from their links). The old
    /// fields Link and HdlcMode are gone; a client that still sends them changes no link. FrameLogEnabled switches the
    /// frame log on: every raw frame sent and received on every link is written to FrameLogPath (empty for
    /// xmsg-frames.log in the node's state folder), one line each with the time, link, direction and bytes in hex.
    /// Before a line would take the file over FrameLogMaxBytes (at least 4096) it is renamed to .1, older ones move up,
    /// and only FrameLogFiles old files (1 to 100) are kept, so the log cannot fill the disc. A frame log field left
    /// null or 0 keeps the stored value. A refused setting comes back with the reason in plain words and nothing is
    /// saved.
    /// </remarks>
    /// <param name="settings">
    /// Every setting; <see cref="XmsgNodeSettingsDto.NewProgramToken"/> null keeps the token, empty removes it. A link
    /// field left null (or 0 for a number, or an empty Ethernet) keeps the stored value.
    /// </param>
    /// <returns>
    /// The saved settings envelope, or null on failure.
    /// </returns>
    public Task<ApiResponse<XmsgNodeSettingsDto>?> UpdateXmsgNodeSettingsAsync(XmsgNodeSettingsDto settings) =>
        PutAsync<XmsgNodeSettingsDto, XmsgNodeSettingsDto>("update XMSG node settings", "/api/v1/xmsgnode/settings", settings);

    /// <summary>
    /// Gets the built-in accounts that still accept the public default password, so RetroAdmin can warn.
    /// </summary>
    /// <returns>
    /// The user names (empty when none), or null on failure.
    /// </returns>
    public Task<ApiResponse<string[]>?> GetDefaultPasswordAccountsAsync() =>
        GetAsync<string[]>("get accounts with the default password", "/api/v1/security/default-passwords");

    /// <summary>
    /// Gets the traffic limits and audit log settings (security-config.json).
    /// </summary>
    /// <returns>
    /// Settings envelope, or null on failure.
    /// </returns>
    public Task<ApiResponse<SecuritySettingsDto>?> GetSecuritySettingsAsync() =>
        GetAsync<SecuritySettingsDto>("get security settings", "/api/v1/security/settings");

    /// <summary>
    /// Saves the traffic limits and audit log settings. They take effect when the server is restarted.
    /// </summary>
    /// <param name="settings">
    /// Every setting.
    /// </param>
    /// <returns>
    /// The saved settings envelope, or null on failure.
    /// </returns>
    public Task<ApiResponse<SecuritySettingsDto>?> UpdateSecuritySettingsAsync(SecuritySettingsDto settings) =>
        PutAsync<SecuritySettingsDto, SecuritySettingsDto>("update security settings", "/api/v1/security/settings", settings);

    /// <summary>
    /// Gets the mounted volumes list (mounts.json). Passwords are never sent.
    /// </summary>
    /// <returns>
    /// The list envelope, or null on failure.
    /// </returns>
    public Task<ApiResponse<List<MountDto>>?> GetMountsAsync() =>
        GetAsync<List<MountDto>>("get mounted volumes", "/api/v1/mounts");

    /// <summary>
    /// Replaces the mounted volumes list. It takes effect when the server is restarted.
    /// </summary>
    /// <param name="mounts">
    /// Every volume; <see cref="MountDto.NewPassword"/> null keeps a stored password, empty removes it.
    /// </param>
    /// <returns>
    /// The saved list envelope, or null on failure.
    /// </returns>
    public Task<ApiResponse<List<MountDto>>?> UpdateMountsAsync(List<MountDto> mounts) =>
        PutAsync<List<MountDto>, List<MountDto>>("update mounted volumes", "/api/v1/mounts", mounts);

    /// <summary>
    /// Gets RetroServer's start-up settings (appsettings.json). The Azure connection string is never sent.
    /// </summary>
    /// <returns>
    /// Settings envelope, or null on failure.
    /// </returns>
    public Task<ApiResponse<StartupSettingsDto>?> GetStartupSettingsAsync() =>
        GetAsync<StartupSettingsDto>("get start-up settings", "/api/v1/startup");

    /// <summary>
    /// Saves RetroServer's start-up settings. They take effect when the server is restarted.
    /// </summary>
    /// <param name="settings">
    /// Every setting.
    /// </param>
    /// <returns>
    /// The saved settings envelope, or null on failure.
    /// </returns>
    public Task<ApiResponse<StartupSettingsDto>?> UpdateStartupSettingsAsync(StartupSettingsDto settings) =>
        PutAsync<StartupSettingsDto, StartupSettingsDto>("update start-up settings", "/api/v1/startup", settings);

    /// <summary>
    /// Gets the general server settings (server-settings.json): LogLevel and MaxLogEntries.
    /// </summary>
    /// <returns>
    /// Settings envelope, or null on failure.
    /// </returns>
    public Task<ApiResponse<ServerSettingsDto>?> GetServerSettingsAsync() =>
        GetAsync<ServerSettingsDto>("get server settings", "/api/v1/settings/server");

    /// <summary>
    /// Changes the general server settings. LogLevel and MaxLogEntries take effect at once, in the log
    /// buffer the Logs page reads. Whether a protocol server runs is not set here: see <see cref="SetProtocolEnabledAsync"/>.
    /// </summary>
    /// <param name="request">
    /// The values to change; a property left null keeps its current value.
    /// </param>
    /// <returns>
    /// The saved settings envelope, or null on failure. A log level that is not a level name, or a
    /// MaxLogEntries below 1, is refused and nothing is saved.
    /// </returns>
    public Task<ApiResponse<ServerSettingsDto>?> UpdateServerSettingsAsync(UpdateServerSettingsRequest request) =>
        PutAsync<UpdateServerSettingsRequest, ServerSettingsDto>("update server settings", "/api/v1/settings/server", request);

    /// <summary>
    /// Moves today's files into the shared layout under the storage's one root, or lists the moves without
    /// making them (a dry run).
    /// </summary>
    /// <remarks>
    /// The layout is users/NAME/econet (Acorn files), users/NAME/cosmos (ND files), users/NAME/tnfs (Atari
    /// and Spectrum files), users/NAME/shared (seen by every protocol) and public (seen by everyone). The
    /// move never runs by itself. Run it first with Apply false: nothing is changed and every move is listed,
    /// with the reason for each file or folder that is not moved. Then run it with Apply true. Nothing is
    /// ever overwritten, disk images are never touched, and the shared Econet USER folder stays where it is,
    /// because it belongs to every user at once. Restart the server after the move so every server uses the
    /// root.
    /// </remarks>
    /// <param name="request">
    /// Apply: true makes the moves, false is the dry run. Root: the root to move into; empty uses the root
    /// saved in the shared storage's folder settings.
    /// </param>
    /// <returns>
    /// Every file and folder looked at, with the counts; null on failure (no shared storage, or no root).
    /// </returns>
    public Task<ApiResponse<StorageLayoutMoveResultDto>?> MoveToStorageLayoutAsync(StorageLayoutMoveRequest request) =>
        PostAsync<StorageLayoutMoveRequest, StorageLayoutMoveResultDto>("move files into the storage layout", "/api/v1/storage-layout/move", request);

    /// <summary>
    /// Lists the storages that have folder settings (home folders, public folder, mapped folders, default user).
    /// </summary>
    /// <remarks>
    /// The shared storage, each volume, each Econet disc, and each pack of the COSMOS file server. A pack's id
    /// is cosmos-pack: and its name, the same id the rights calls take, so the same id also browses its files
    /// and their rights.
    /// </remarks>
    /// <returns>
    /// List envelope, or null on failure.
    /// </returns>
    public Task<ApiResponse<List<StorageFolderStorageDto>>?> GetStorageFolderStoragesAsync() =>
        GetAsync<List<StorageFolderStorageDto>>("list storages with folder settings", "/api/v1/storage-folders");

    /// <summary>
    /// Gets the folder settings of one storage.
    /// </summary>
    /// <param name="storageId">
    /// The storage id from <see cref="GetStorageFolderStoragesAsync"/>.
    /// </param>
    /// <returns>
    /// Settings envelope, or null on failure.
    /// </returns>
    public Task<ApiResponse<StorageFolderSettingsDto>?> GetStorageFolderSettingsAsync(string storageId) =>
        GetAsync<StorageFolderSettingsDto>("get storage folder settings", "/api/v1/storage-folders/" + Uri.EscapeDataString(storageId));

    /// <summary>
    /// Saves the folder settings of one storage. New TNFS mounts and Econet logins use them at once, with no
    /// restart; connected clients keep their folders until they connect again.
    /// </summary>
    /// <remarks>
    /// A COSMOS pack has one folder per user, set by the file server, so only its rights check can be changed:
    /// that is the pack's security setting (on: rights are checked and only known users get in). Any other
    /// change to a pack's folders is refused.
    /// </remarks>
    /// <param name="storageId">
    /// The storage id from <see cref="GetStorageFolderStoragesAsync"/>.
    /// </param>
    /// <param name="settings">
    /// Every setting; an empty value means the setting is not used.
    /// </param>
    /// <returns>
    /// The saved settings envelope, or null on failure.
    /// </returns>
    public Task<ApiResponse<StorageFolderSettingsDto>?> UpdateStorageFolderSettingsAsync(string storageId, StorageFolderSettingsDto settings) =>
        PutAsync<StorageFolderSettingsDto, StorageFolderSettingsDto>("update storage folder settings", "/api/v1/storage-folders/" + Uri.EscapeDataString(storageId), settings);

    /// <summary>
    /// Lists one folder of a storage, with the owner and a rights summary of each entry.
    /// </summary>
    /// <param name="storageId">
    /// Which storage: an id from <see cref="GetStorageFolderStoragesAsync"/>, or a COSMOS file server pack
    /// written as <c>cosmos-pack:</c> and the pack name (for example <c>cosmos-pack:PACK-ONE</c>) or as the
    /// bare pack name. A pack's top folder holds one folder per SINTRAN user.
    /// </param>
    /// <param name="path">
    /// The folder, relative to the top of the storage; empty for the top.
    /// </param>
    /// <returns>
    /// Folder envelope, or null on failure.
    /// </returns>
    public Task<ApiResponse<RightsFolderDto>?> GetRightsFolderAsync(string storageId, string path) =>
        GetAsync<RightsFolderDto>("list a folder with rights", "/api/v1/rights/" + Uri.EscapeDataString(storageId) + "?path=" + Uri.EscapeDataString(path ?? string.Empty));

    /// <summary>
    /// Gets the owner and the rights of one file or folder.
    /// </summary>
    /// <param name="storageId">
    /// Which storage: an id from <see cref="GetStorageFolderStoragesAsync"/>, or a COSMOS file server pack
    /// written as <c>cosmos-pack:</c> and the pack name (for example <c>cosmos-pack:PACK-ONE</c>) or as the
    /// bare pack name. A pack's top folder holds one folder per SINTRAN user.
    /// </param>
    /// <param name="path">
    /// The entry, relative to the top of the storage.
    /// </param>
    /// <returns>
    /// Rights envelope, or null on failure.
    /// </returns>
    public Task<ApiResponse<FileRightsDto>?> GetRightsAsync(string storageId, string path) =>
        GetAsync<FileRightsDto>("get rights", "/api/v1/rights/" + Uri.EscapeDataString(storageId) + "/entry?path=" + Uri.EscapeDataString(path ?? string.Empty));

    /// <summary>
    /// Changes the owner and the rights of one file or folder. On a COSMOS pack the rights are the SINTRAN
    /// ones: public, friend and own, each a set of letters, and they decide what another user logged in on
    /// the file server may do with the file. A change the storage cannot keep (an owner other than the user
    /// whose folder holds a file on a SINTRAN disk image, or grants to other users or groups there) answers
    /// with a failure that says so, and nothing is changed.
    /// </summary>
    /// <param name="storageId">
    /// Which storage: an id from <see cref="GetStorageFolderStoragesAsync"/>, or a COSMOS file server pack
    /// written as <c>cosmos-pack:</c> and the pack name (for example <c>cosmos-pack:PACK-ONE</c>) or as the
    /// bare pack name. A pack's top folder holds one folder per SINTRAN user.
    /// </param>
    /// <param name="path">
    /// The entry, relative to the top of the storage.
    /// </param>
    /// <param name="rights">
    /// The owner, the three levels as letters, and the lock.
    /// </param>
    /// <returns>
    /// The stored rights envelope, or null on failure.
    /// </returns>
    public Task<ApiResponse<FileRightsDto>?> UpdateRightsAsync(string storageId, string path, FileRightsDto rights) =>
        PutAsync<FileRightsDto, FileRightsDto>("update rights", "/api/v1/rights/" + Uri.EscapeDataString(storageId) + "/entry?path=" + Uri.EscapeDataString(path ?? string.Empty), rights);

    /// <summary>
    /// Lists a user's friends.
    /// </summary>
    /// <param name="userId">
    /// The user id.
    /// </param>
    /// <returns>
    /// Friend list envelope, or null on failure.
    /// </returns>
    public Task<ApiResponse<List<FriendDto>>?> GetFriendsAsync(string userId) =>
        GetAsync<List<FriendDto>>("list friends", "/api/v1/users/" + Uri.EscapeDataString(userId) + "/friends");

    /// <summary>
    /// Adds a friend to a user's friend list, or changes its letters. At most eight friends per user.
    /// </summary>
    /// <param name="userId">
    /// The user whose friend list is changed.
    /// </param>
    /// <param name="friendUserId">
    /// The user to make a friend.
    /// </param>
    /// <param name="rights">
    /// The friend's letters R W A C D; empty gives RWA.
    /// </param>
    /// <returns>
    /// The stored friend envelope, or null on failure.
    /// </returns>
    public Task<ApiResponse<FriendDto>?> SetFriendAsync(string userId, string friendUserId, string rights) =>
        PutAsync<SetFriendRequest, FriendDto>("set friend", "/api/v1/users/" + Uri.EscapeDataString(userId) + "/friends/" + Uri.EscapeDataString(friendUserId), new SetFriendRequest { Rights = rights ?? string.Empty });

    /// <summary>
    /// Takes a friend off a user's friend list.
    /// </summary>
    /// <param name="userId">
    /// The user whose friend list is changed.
    /// </param>
    /// <param name="friendUserId">
    /// The friend to remove.
    /// </param>
    /// <returns>
    /// Envelope, or null on failure.
    /// </returns>
    public Task<ApiResponse<object>?> RemoveFriendAsync(string userId, string friendUserId) =>
        DeleteAsync<object>("remove friend", "/api/v1/users/" + Uri.EscapeDataString(userId) + "/friends/" + Uri.EscapeDataString(friendUserId));

    /// <summary>
    /// Lists the packs of the COSMOS file server; the first is the default.
    /// </summary>
    /// <returns>
    /// Packs envelope, or null on failure (also when the file server is off).
    /// </returns>
    public Task<ApiResponse<List<CosmosPackDto>>?> GetCosmosPacksAsync() =>
        GetAsync<List<CosmosPackDto>>("list COSMOS packs", "/api/v1/cosmos-packs");

    /// <summary>
    /// Adds a COSMOS pack: a folder, a SINTRAN image or a Norsk Data archive image. It is served at once
    /// and kept after a restart.
    /// </summary>
    /// <param name="request">
    /// The pack setting.
    /// </param>
    /// <returns>
    /// The packs after the change, or null on failure (a name already taken is a failure).
    /// </returns>
    public Task<ApiResponse<List<CosmosPackDto>>?> AddCosmosPackAsync(CosmosPackAddRequest request) =>
        PostAsync<CosmosPackAddRequest, List<CosmosPackDto>>("add COSMOS pack", "/api/v1/cosmos-packs", request);

    /// <summary>
    /// Removes a COSMOS pack and closes its folder or image.
    /// </summary>
    /// <param name="name">
    /// The pack name.
    /// </param>
    /// <returns>
    /// The packs after the change, or null on failure.
    /// </returns>
    public Task<ApiResponse<List<CosmosPackDto>>?> RemoveCosmosPackAsync(string name) =>
        DeleteAsync<List<CosmosPackDto>>("remove COSMOS pack", "/api/v1/cosmos-packs/" + Uri.EscapeDataString(name));

    /// <summary>
    /// Renames a COSMOS pack.
    /// </summary>
    /// <param name="name">
    /// The pack's current name.
    /// </param>
    /// <param name="newName">
    /// The new name; another pack must not have it.
    /// </param>
    /// <returns>
    /// The packs after the change, or null on failure.
    /// </returns>
    public Task<ApiResponse<List<CosmosPackDto>>?> RenameCosmosPackAsync(string name, string newName) =>
        PutAsync<CosmosPackRenameRequest, List<CosmosPackDto>>("rename COSMOS pack", "/api/v1/cosmos-packs/" + Uri.EscapeDataString(name) + "/name", new CosmosPackRenameRequest { NewName = newName });

    /// <summary>
    /// Makes a COSMOS pack read-only or writable.
    /// </summary>
    /// <param name="name">
    /// The pack name.
    /// </param>
    /// <param name="readOnly">
    /// True to refuse every change.
    /// </param>
    /// <returns>
    /// The packs after the change, or null on failure.
    /// </returns>
    public Task<ApiResponse<List<CosmosPackDto>>?> SetCosmosPackReadOnlyAsync(string name, bool readOnly) =>
        PutAsync<CosmosPackReadOnlyRequest, List<CosmosPackDto>>("set COSMOS pack read-only", "/api/v1/cosmos-packs/" + Uri.EscapeDataString(name) + "/read-only", new CosmosPackReadOnlyRequest { ReadOnly = readOnly });

    /// <summary>
    /// Turns a COSMOS pack's security on or off.
    /// </summary>
    /// <param name="name">
    /// The pack name.
    /// </param>
    /// <param name="security">
    /// True to let in only users in the shared user list.
    /// </param>
    /// <returns>
    /// The packs after the change, or null on failure.
    /// </returns>
    public Task<ApiResponse<List<CosmosPackDto>>?> SetCosmosPackSecurityAsync(string name, bool security) =>
        PutAsync<CosmosPackSecurityRequest, List<CosmosPackDto>>("set COSMOS pack security", "/api/v1/cosmos-packs/" + Uri.EscapeDataString(name) + "/security", new CosmosPackSecurityRequest { Security = security });

    /// <summary>
    /// Searches the Norsk Data archive by id, pack name, image name or product.
    /// </summary>
    /// <param name="text">
    /// The text to look for; empty gives every image.
    /// </param>
    /// <returns>
    /// The matching images, or null on failure.
    /// </returns>
    public Task<ApiResponse<List<ArchiveImageDto>>?> SearchArchiveAsync(string? text) =>
        GetAsync<List<ArchiveImageDto>>("search the Norsk Data archive", "/api/v1/archive/search?text=" + Uri.EscapeDataString(text ?? string.Empty));

    /// <summary>
    /// Mounts a Norsk Data archive image as a read-only COSMOS pack.
    /// </summary>
    /// <param name="md5">
    /// The image's MD5 from <see cref="SearchArchiveAsync"/>.
    /// </param>
    /// <param name="request">
    /// The pack name and security setting.
    /// </param>
    /// <returns>
    /// The packs after the change, or null on failure.
    /// </returns>
    public Task<ApiResponse<List<CosmosPackDto>>?> MountArchiveImageAsync(string md5, ArchiveMountRequest request) =>
        PostAsync<ArchiveMountRequest, List<CosmosPackDto>>("mount Norsk Data archive image", "/api/v1/archive/" + Uri.EscapeDataString(md5) + "/mount", request);

    /// <summary>
    /// Gets everything the Norsk Data archive's catalogue says about one image.
    /// </summary>
    /// <param name="md5">
    /// The image's MD5 from <see cref="SearchArchiveAsync"/>.
    /// </param>
    /// <returns>
    /// The record, or null on failure.
    /// </returns>
    public Task<ApiResponse<ArchiveRecordDto>?> GetArchiveRecordAsync(string md5) =>
        GetAsync<ArchiveRecordDto>("get Norsk Data archive record", "/api/v1/archive/" + Uri.EscapeDataString(md5));

    /// <summary>
    /// Reads one file from a Norsk Data archive image without mounting it.
    /// </summary>
    /// <param name="md5">
    /// The image's MD5.
    /// </param>
    /// <param name="user">
    /// The SINTRAN user the file belongs to.
    /// </param>
    /// <param name="name">
    /// The file name with its type, for example HELLO:SYMB.
    /// </param>
    /// <returns>
    /// The bytes, or null on failure. Files over 4 MiB are refused.
    /// </returns>
    public Task<ApiResponse<FileContentDto>?> ReadArchiveFileAsync(string md5, string user, string name) =>
        GetAsync<FileContentDto>("read Norsk Data archive file", "/api/v1/archive/" + Uri.EscapeDataString(md5) + "/files?user=" + Uri.EscapeDataString(user) + "&name=" + Uri.EscapeDataString(name));

    /// <summary>
    /// Lists every file of every user of a COSMOS pack.
    /// </summary>
    /// <param name="pack">
    /// The pack name.
    /// </param>
    /// <returns>
    /// The files, or null on failure.
    /// </returns>
    public Task<ApiResponse<List<NdfsFileDto>>?> ListCosmosPackFilesAsync(string pack) =>
        GetAsync<List<NdfsFileDto>>("list COSMOS pack files", "/api/v1/cosmos-packs/" + Uri.EscapeDataString(pack) + "/listing");

    /// <summary>
    /// Reads one file of a COSMOS pack.
    /// </summary>
    /// <param name="pack">
    /// The pack name.
    /// </param>
    /// <param name="user">
    /// The SINTRAN user the file belongs to.
    /// </param>
    /// <param name="name">
    /// The file name with its type, for example HELLO:SYMB.
    /// </param>
    /// <returns>
    /// The bytes, or null on failure. Files over 4 MiB are refused.
    /// </returns>
    public Task<ApiResponse<FileContentDto>?> ReadCosmosPackFileAsync(string pack, string user, string name) =>
        GetAsync<FileContentDto>("read COSMOS pack file", "/api/v1/cosmos-packs/" + Uri.EscapeDataString(pack) + "/files?user=" + Uri.EscapeDataString(user) + "&name=" + Uri.EscapeDataString(name));

    /// <summary>
    /// Lists the top folders the folder picker may show.
    /// </summary>
    /// <returns>
    /// The top folders, or null on failure.
    /// </returns>
    public Task<ApiResponse<List<HostFolderRootDto>>?> GetHostFolderRootsAsync() =>
        GetAsync<List<HostFolderRootDto>>("list picker folders", "/api/v1/host-folders/roots");

    /// <summary>
    /// Adds a top folder the folder picker may show.
    /// </summary>
    /// <param name="path">
    /// The folder's full path on the server computer.
    /// </param>
    /// <returns>
    /// The top folders after the change, or null on failure.
    /// </returns>
    public Task<ApiResponse<List<HostFolderRootDto>>?> AddHostFolderRootAsync(string path) =>
        PostAsync<HostFolderRootRequest, List<HostFolderRootDto>>("add picker folder", "/api/v1/host-folders/roots", new HostFolderRootRequest { Path = path });

    /// <summary>
    /// Removes a top folder from the folder picker's list. Nothing on the disk is touched.
    /// </summary>
    /// <param name="path">
    /// The folder's path as the list gives it.
    /// </param>
    /// <returns>
    /// The top folders after the change, or null on failure.
    /// </returns>
    public Task<ApiResponse<List<HostFolderRootDto>>?> RemoveHostFolderRootAsync(string path) =>
        DeleteAsync<List<HostFolderRootDto>>("remove picker folder", "/api/v1/host-folders/roots?path=" + Uri.EscapeDataString(path));

    /// <summary>
    /// Lists what is inside a folder under one of the picker's top folders.
    /// </summary>
    /// <param name="path">
    /// The folder; null or empty lists the top folders themselves.
    /// </param>
    /// <param name="extensions">
    /// File endings to show, separated by commas, for example ".img,.img.gz"; null shows every file.
    /// </param>
    /// <returns>
    /// Folders, then files, or null on failure.
    /// </returns>
    public Task<ApiResponse<List<HostFolderEntryDto>>?> BrowseHostFolderAsync(string? path, string? extensions) =>
        GetAsync<List<HostFolderEntryDto>>("browse folder", "/api/v1/host-folders/browse?path=" + Uri.EscapeDataString(path ?? string.Empty) + "&extensions=" + Uri.EscapeDataString(extensions ?? string.Empty));

    /// <summary>
    /// Gets the TNFS sessions currently mounted.
    /// </summary>
    /// <returns>
    /// Sessions envelope, or null on failure.
    /// </returns>
    public Task<ApiResponse<TnfsSessionsResponse>?> GetTnfsSessionsAsync() =>
        GetAsync<TnfsSessionsResponse>("get TNFS sessions", "/api/v1/tnfs/sessions");

    /// <summary>
    /// Gets recent log entries.
    /// </summary>
    /// <param name="limit">
    /// Maximum number of entries to return.
    /// </param>
    /// <returns>
    /// Log list envelope, or null on failure.
    /// </returns>
    public Task<ApiResponse<LogListResponse>?> GetLogsAsync(int limit = 100) =>
        GetAsync<LogListResponse>("get logs", $"/api/v1/logs?limit={limit}");

    // ============================ settings ============================

    /// <summary>
    /// Gets the TNFS settings.
    /// </summary>
    /// <remarks>
    /// Besides ports and limits, the reply holds AllowedAddresses (the address ranges clients may mount
    /// from, empty for every address) and AllowAnonymous (whether a client with no user name may mount,
    /// read-only).
    /// </remarks>
    /// <returns>
    /// Settings envelope, or null on failure.
    /// </returns>
    public Task<ApiResponse<TnfsSettingsDto>?> GetTnfsSettingsAsync() =>
        GetAsync<TnfsSettingsDto>("get TNFS settings", "/api/v1/settings/tnfs");

    /// <summary>
    /// Updates the TNFS settings.
    /// </summary>
    /// <remarks>
    /// Fields left null keep their value. AllowedAddresses is the list of address ranges (CIDR, IPv4 or
    /// IPv6, such as 192.168.1.0/24) clients may mount from, an empty list for every address; a range
    /// that cannot be read refuses the change. AllowAnonymous says whether a client may mount with no
    /// user name, and such a client may only list and read. A UDP sender address can be faked on the
    /// local network, so the ranges keep out the wider world but do not prove who a client is. The
    /// TNFS server reads the settings when it starts.
    /// </remarks>
    /// <param name="request">
    /// Fields to update.
    /// </param>
    /// <returns>
    /// Updated settings envelope, or null on failure.
    /// </returns>
    public Task<ApiResponse<TnfsSettingsDto>?> UpdateTnfsSettingsAsync(UpdateTnfsSettingsRequest request) =>
        PutAsync<UpdateTnfsSettingsRequest, TnfsSettingsDto>("update TNFS settings",
            "/api/v1/settings/tnfs", request);

    /// <summary>
    /// Gets the Econet settings.
    /// </summary>
    /// <returns>
    /// Settings envelope, or null on failure.
    /// </returns>
    public Task<ApiResponse<EconetSettingsDto>?> GetEconetSettingsAsync() =>
        GetAsync<EconetSettingsDto>("get Econet settings", "/api/v1/settings/econet");

    /// <summary>
    /// Updates the Econet settings.
    /// </summary>
    /// <remarks>
    /// Fields left null keep their value. A change takes effect when the server starts.
    /// RemoteManagement switches on Econet function 60h, remote management from a BBC Micro: when
    /// on, a logged-on Econet system user can read the server version, look up a user, read and
    /// change the server's file settings, shut the Econet file server down and log stations off
    /// from a BBC. It is off by default; Acorn's Level 3 file server has no such function, and when
    /// off the server answers it as Level 3 answers a function it does not have.
    /// </remarks>
    /// <param name="request">
    /// Fields to update.
    /// </param>
    /// <returns>
    /// Updated settings envelope, or null on failure.
    /// </returns>
    public Task<ApiResponse<EconetSettingsDto>?> UpdateEconetSettingsAsync(UpdateEconetSettingsRequest request) =>
        PutAsync<UpdateEconetSettingsRequest, EconetSettingsDto>("update Econet settings",
            "/api/v1/settings/econet", request);

    // ============================ volumes ============================

    /// <summary>
    /// Lists mounted volumes.
    /// </summary>
    /// <returns>
    /// Volume list envelope, or null on failure.
    /// </returns>
    public Task<ApiResponse<VolumeListResponse>?> GetVolumesAsync() =>
        GetAsync<VolumeListResponse>("get volumes", "/api/v1/volumes");

    /// <summary>
    /// Disposes the HttpClient, but only if this instance was the one that created it.
    /// </summary>
    public void Dispose()
    {
        if (_ownsHttpClient) _httpClient.Dispose();
    }
}
