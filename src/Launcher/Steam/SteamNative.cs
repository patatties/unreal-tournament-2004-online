using System.Runtime.InteropServices;

namespace UT2004Online.Steam;

/// <summary>
/// Dunne laag op de flat API van steam_api64.dll (Steamworks SDK 1.65). Alles via function pointers uit
/// <see cref="NativeLibrary.GetExport"/>: geen marshalling-stubs, geen reflectie, dus NativeAOT-veilig, en een
/// ontbrekende dll of export geeft een nette fout in plaats van een crash.
/// C++-bool = 1 byte (hier <c>byte</c>), CSteamID = uint64, strings = UTF-8.
/// </summary>
internal sealed unsafe class SteamNative
{
    public const string DllName = "steam_api64.dll";

    // Callback-id's (k_iSteam...Callbacks + n) uit de SDK-headers.
    public const int CB_GameLobbyJoinRequested = 333;      // ISteamFriends
    public const int CB_GameRichPresenceJoinRequested = 337;
    public const int CB_LobbyInvite = 503;                  // ISteamMatchmaking
    public const int CB_LobbyEnter = 504;
    public const int CB_LobbyDataUpdate = 505;
    public const int CB_LobbyChatUpdate = 506;
    public const int CB_LobbyMatchList = 510;
    public const int CB_LobbyCreated = 513;
    public const int CB_SteamAPICallCompleted = 703;        // ISteamUtils
    public const int CB_NetMessagesSessionRequest = 1251;   // ISteamNetworkingMessages
    public const int CB_NetMessagesSessionFailed = 1252;

    public const int k_ELobbyComparisonEqual = 0;
    public const int k_ELobbyDistanceFilterWorldwide = 3;
    public const int k_ELobbyTypeFriendsOnly = 1, k_ELobbyTypePublic = 2;
    public const int k_EFriendFlagImmediate = 4;
    public const int k_ESteamNetworkingIdentityType_SteamID = 16;
    public const int k_EResultOK = 1;
    public const int SendFlags = 0 /*Unreliable*/ | 1 /*NoNagle*/ | 4 /*NoDelay*/ | 32 /*AutoRestartBrokenSession*/;

    [StructLayout(LayoutKind.Sequential)]
    public struct CallbackMsg { public int SteamUser; public int Callback; public byte* Param; public int ParamSize; }

    /// <summary>SteamNetworkingIdentity: 136 bytes (type, size, union van 128 bytes).</summary>
    [StructLayout(LayoutKind.Explicit, Size = 136)]
    public struct NetIdentity
    {
        [FieldOffset(0)] public int Type;
        [FieldOffset(4)] public int Size;
        [FieldOffset(8)] public ulong SteamId;
        public static NetIdentity For(ulong id) => new() { Type = k_ESteamNetworkingIdentityType_SteamID, Size = 8, SteamId = id };
    }

    // SteamNetworkingMessage_t (x64): m_pData @0, m_cbSize @8, m_conn @12, m_identityPeer @16 (136), ... m_nChannel @192.
    public const int Msg_Data = 0, Msg_Size = 8, Msg_IdentityPeer = 16, Msg_Channel = 192;

    private readonly nint _lib;

    // Globaal
    public readonly delegate* unmanaged[Cdecl]<byte*, int> InitFlat;
    public readonly delegate* unmanaged[Cdecl]<void> Shutdown;
    public readonly delegate* unmanaged[Cdecl]<byte> IsSteamRunning;
    public readonly delegate* unmanaged[Cdecl]<void> ManualDispatch_Init;
    public readonly delegate* unmanaged[Cdecl]<int> GetHSteamPipe;
    public readonly delegate* unmanaged[Cdecl]<int, void> ManualDispatch_RunFrame;
    public readonly delegate* unmanaged[Cdecl]<int, CallbackMsg*, byte> ManualDispatch_GetNextCallback;
    public readonly delegate* unmanaged[Cdecl]<int, void> ManualDispatch_FreeLastCallback;
    public readonly delegate* unmanaged[Cdecl]<int, ulong, void*, int, int, byte*, byte> ManualDispatch_GetAPICallResult;

    // Interfaces
    public readonly delegate* unmanaged[Cdecl]<nint> SteamMatchmaking;
    public readonly delegate* unmanaged[Cdecl]<nint> SteamFriends;
    public readonly delegate* unmanaged[Cdecl]<nint> SteamUser;
    public readonly delegate* unmanaged[Cdecl]<nint> SteamUtils;
    public readonly delegate* unmanaged[Cdecl]<nint> SteamNetworkingMessages;
    public readonly delegate* unmanaged[Cdecl]<nint> SteamNetworkingUtils;

    // ISteamMatchmaking
    public readonly delegate* unmanaged[Cdecl]<nint, int, int, ulong> CreateLobby;
    public readonly delegate* unmanaged[Cdecl]<nint, ulong> RequestLobbyList;
    public readonly delegate* unmanaged[Cdecl]<nint, byte*, byte*, int, void> AddRequestLobbyListStringFilter;
    public readonly delegate* unmanaged[Cdecl]<nint, int, void> AddRequestLobbyListDistanceFilter;
    public readonly delegate* unmanaged[Cdecl]<nint, int, void> AddRequestLobbyListResultCountFilter;
    public readonly delegate* unmanaged[Cdecl]<nint, int, ulong> GetLobbyByIndex;
    public readonly delegate* unmanaged[Cdecl]<nint, ulong, ulong> JoinLobby;
    public readonly delegate* unmanaged[Cdecl]<nint, ulong, byte> RequestLobbyData;
    public readonly delegate* unmanaged[Cdecl]<nint, ulong, void> LeaveLobby;
    public readonly delegate* unmanaged[Cdecl]<nint, ulong, byte*, byte*> GetLobbyData;
    public readonly delegate* unmanaged[Cdecl]<nint, ulong, byte*, byte*, byte> SetLobbyData;
    public readonly delegate* unmanaged[Cdecl]<nint, ulong, byte, byte> SetLobbyJoinable;
    public readonly delegate* unmanaged[Cdecl]<nint, ulong, ulong> GetLobbyOwner;
    public readonly delegate* unmanaged[Cdecl]<nint, ulong, int> GetNumLobbyMembers;
    public readonly delegate* unmanaged[Cdecl]<nint, ulong, int, ulong> GetLobbyMemberByIndex;
    public readonly delegate* unmanaged[Cdecl]<nint, ulong, ulong, byte> InviteUserToLobby;

    // ISteamFriends
    public readonly delegate* unmanaged[Cdecl]<nint, ulong, void> ActivateGameOverlayInviteDialog;
    public readonly delegate* unmanaged[Cdecl]<nint, byte*, byte*, byte> SetRichPresence;
    public readonly delegate* unmanaged[Cdecl]<nint, void> ClearRichPresence;
    public readonly delegate* unmanaged[Cdecl]<nint, byte*> GetPersonaName;
    public readonly delegate* unmanaged[Cdecl]<nint, int, int> GetFriendCount;
    public readonly delegate* unmanaged[Cdecl]<nint, int, int, ulong> GetFriendByIndex;
    public readonly delegate* unmanaged[Cdecl]<nint, ulong, byte*> GetFriendPersonaName;
    public readonly delegate* unmanaged[Cdecl]<nint, ulong, int> GetFriendPersonaState;

    // ISteamUser / ISteamUtils / ISteamNetworkingUtils
    public readonly delegate* unmanaged[Cdecl]<nint, ulong> GetSteamID;
    public readonly delegate* unmanaged[Cdecl]<nint, byte> IsOverlayEnabled;
    public readonly delegate* unmanaged[Cdecl]<nint, void> InitRelayNetworkAccess;

    // ISteamNetworkingMessages
    public readonly delegate* unmanaged[Cdecl]<nint, NetIdentity*, void*, uint, int, int, int> SendMessageToUser;
    public readonly delegate* unmanaged[Cdecl]<nint, int, nint*, int, int> ReceiveMessagesOnChannel;
    public readonly delegate* unmanaged[Cdecl]<nint, NetIdentity*, byte> AcceptSessionWithUser;
    public readonly delegate* unmanaged[Cdecl]<nint, NetIdentity*, byte> CloseSessionWithUser;
    public readonly delegate* unmanaged[Cdecl]<nint, void> MessageRelease;

    /// <summary>Laadt de dll en alle exports. Geeft null + reden als iets ontbreekt.</summary>
    public static SteamNative? TryLoad(string dllPath, out string error)
    {
        error = "";
        if (!File.Exists(dllPath)) { error = $"{DllName} ontbreekt ({dllPath})"; return null; }
        if (!NativeLibrary.TryLoad(dllPath, out var lib)) { error = $"{DllName} kan niet geladen worden"; return null; }
        try { return new SteamNative(lib); }
        catch (EntryPointNotFoundException e) { error = $"{DllName}: export ontbreekt ({e.Message})"; NativeLibrary.Free(lib); return null; }
    }

    private SteamNative(nint lib)
    {
        _lib = lib;
        InitFlat = (delegate* unmanaged[Cdecl]<byte*, int>)E("SteamAPI_InitFlat");
        Shutdown = (delegate* unmanaged[Cdecl]<void>)E("SteamAPI_Shutdown");
        IsSteamRunning = (delegate* unmanaged[Cdecl]<byte>)E("SteamAPI_IsSteamRunning");
        ManualDispatch_Init = (delegate* unmanaged[Cdecl]<void>)E("SteamAPI_ManualDispatch_Init");
        GetHSteamPipe = (delegate* unmanaged[Cdecl]<int>)E("SteamAPI_GetHSteamPipe");
        ManualDispatch_RunFrame = (delegate* unmanaged[Cdecl]<int, void>)E("SteamAPI_ManualDispatch_RunFrame");
        ManualDispatch_GetNextCallback = (delegate* unmanaged[Cdecl]<int, CallbackMsg*, byte>)E("SteamAPI_ManualDispatch_GetNextCallback");
        ManualDispatch_FreeLastCallback = (delegate* unmanaged[Cdecl]<int, void>)E("SteamAPI_ManualDispatch_FreeLastCallback");
        ManualDispatch_GetAPICallResult = (delegate* unmanaged[Cdecl]<int, ulong, void*, int, int, byte*, byte>)E("SteamAPI_ManualDispatch_GetAPICallResult");

        SteamMatchmaking = (delegate* unmanaged[Cdecl]<nint>)E("SteamAPI_SteamMatchmaking_v009");
        SteamFriends = (delegate* unmanaged[Cdecl]<nint>)E("SteamAPI_SteamFriends_v018");
        SteamUser = (delegate* unmanaged[Cdecl]<nint>)E("SteamAPI_SteamUser_v023");
        SteamUtils = (delegate* unmanaged[Cdecl]<nint>)E("SteamAPI_SteamUtils_v011");
        SteamNetworkingMessages = (delegate* unmanaged[Cdecl]<nint>)E("SteamAPI_SteamNetworkingMessages_SteamAPI_v002");
        SteamNetworkingUtils = (delegate* unmanaged[Cdecl]<nint>)E("SteamAPI_SteamNetworkingUtils_SteamAPI_v004");

        CreateLobby = (delegate* unmanaged[Cdecl]<nint, int, int, ulong>)E("SteamAPI_ISteamMatchmaking_CreateLobby");
        RequestLobbyList = (delegate* unmanaged[Cdecl]<nint, ulong>)E("SteamAPI_ISteamMatchmaking_RequestLobbyList");
        AddRequestLobbyListStringFilter = (delegate* unmanaged[Cdecl]<nint, byte*, byte*, int, void>)E("SteamAPI_ISteamMatchmaking_AddRequestLobbyListStringFilter");
        AddRequestLobbyListDistanceFilter = (delegate* unmanaged[Cdecl]<nint, int, void>)E("SteamAPI_ISteamMatchmaking_AddRequestLobbyListDistanceFilter");
        AddRequestLobbyListResultCountFilter = (delegate* unmanaged[Cdecl]<nint, int, void>)E("SteamAPI_ISteamMatchmaking_AddRequestLobbyListResultCountFilter");
        GetLobbyByIndex = (delegate* unmanaged[Cdecl]<nint, int, ulong>)E("SteamAPI_ISteamMatchmaking_GetLobbyByIndex");
        JoinLobby = (delegate* unmanaged[Cdecl]<nint, ulong, ulong>)E("SteamAPI_ISteamMatchmaking_JoinLobby");
        RequestLobbyData = (delegate* unmanaged[Cdecl]<nint, ulong, byte>)E("SteamAPI_ISteamMatchmaking_RequestLobbyData");
        LeaveLobby = (delegate* unmanaged[Cdecl]<nint, ulong, void>)E("SteamAPI_ISteamMatchmaking_LeaveLobby");
        GetLobbyData = (delegate* unmanaged[Cdecl]<nint, ulong, byte*, byte*>)E("SteamAPI_ISteamMatchmaking_GetLobbyData");
        SetLobbyData = (delegate* unmanaged[Cdecl]<nint, ulong, byte*, byte*, byte>)E("SteamAPI_ISteamMatchmaking_SetLobbyData");
        SetLobbyJoinable = (delegate* unmanaged[Cdecl]<nint, ulong, byte, byte>)E("SteamAPI_ISteamMatchmaking_SetLobbyJoinable");
        GetLobbyOwner = (delegate* unmanaged[Cdecl]<nint, ulong, ulong>)E("SteamAPI_ISteamMatchmaking_GetLobbyOwner");
        GetNumLobbyMembers = (delegate* unmanaged[Cdecl]<nint, ulong, int>)E("SteamAPI_ISteamMatchmaking_GetNumLobbyMembers");
        GetLobbyMemberByIndex = (delegate* unmanaged[Cdecl]<nint, ulong, int, ulong>)E("SteamAPI_ISteamMatchmaking_GetLobbyMemberByIndex");
        InviteUserToLobby = (delegate* unmanaged[Cdecl]<nint, ulong, ulong, byte>)E("SteamAPI_ISteamMatchmaking_InviteUserToLobby");

        ActivateGameOverlayInviteDialog = (delegate* unmanaged[Cdecl]<nint, ulong, void>)E("SteamAPI_ISteamFriends_ActivateGameOverlayInviteDialog");
        SetRichPresence = (delegate* unmanaged[Cdecl]<nint, byte*, byte*, byte>)E("SteamAPI_ISteamFriends_SetRichPresence");
        ClearRichPresence = (delegate* unmanaged[Cdecl]<nint, void>)E("SteamAPI_ISteamFriends_ClearRichPresence");
        GetPersonaName = (delegate* unmanaged[Cdecl]<nint, byte*>)E("SteamAPI_ISteamFriends_GetPersonaName");
        GetFriendCount = (delegate* unmanaged[Cdecl]<nint, int, int>)E("SteamAPI_ISteamFriends_GetFriendCount");
        GetFriendByIndex = (delegate* unmanaged[Cdecl]<nint, int, int, ulong>)E("SteamAPI_ISteamFriends_GetFriendByIndex");
        GetFriendPersonaName = (delegate* unmanaged[Cdecl]<nint, ulong, byte*>)E("SteamAPI_ISteamFriends_GetFriendPersonaName");
        GetFriendPersonaState = (delegate* unmanaged[Cdecl]<nint, ulong, int>)E("SteamAPI_ISteamFriends_GetFriendPersonaState");

        GetSteamID = (delegate* unmanaged[Cdecl]<nint, ulong>)E("SteamAPI_ISteamUser_GetSteamID");
        IsOverlayEnabled = (delegate* unmanaged[Cdecl]<nint, byte>)E("SteamAPI_ISteamUtils_IsOverlayEnabled");
        InitRelayNetworkAccess = (delegate* unmanaged[Cdecl]<nint, void>)E("SteamAPI_ISteamNetworkingUtils_InitRelayNetworkAccess");

        SendMessageToUser = (delegate* unmanaged[Cdecl]<nint, NetIdentity*, void*, uint, int, int, int>)E("SteamAPI_ISteamNetworkingMessages_SendMessageToUser");
        ReceiveMessagesOnChannel = (delegate* unmanaged[Cdecl]<nint, int, nint*, int, int>)E("SteamAPI_ISteamNetworkingMessages_ReceiveMessagesOnChannel");
        AcceptSessionWithUser = (delegate* unmanaged[Cdecl]<nint, NetIdentity*, byte>)E("SteamAPI_ISteamNetworkingMessages_AcceptSessionWithUser");
        CloseSessionWithUser = (delegate* unmanaged[Cdecl]<nint, NetIdentity*, byte>)E("SteamAPI_ISteamNetworkingMessages_CloseSessionWithUser");
        MessageRelease = (delegate* unmanaged[Cdecl]<nint, void>)E("SteamAPI_SteamNetworkingMessage_t_Release");
    }

    private nint E(string name) => NativeLibrary.GetExport(_lib, name);

    /// <summary>Alle exports die we gebruiken (voor de export-test tegen de echte dll).</summary>
    public static readonly string[] RequiredExports =
    [
        "SteamAPI_InitFlat", "SteamAPI_Shutdown", "SteamAPI_IsSteamRunning", "SteamAPI_ManualDispatch_Init", "SteamAPI_GetHSteamPipe",
        "SteamAPI_ManualDispatch_RunFrame", "SteamAPI_ManualDispatch_GetNextCallback", "SteamAPI_ManualDispatch_FreeLastCallback",
        "SteamAPI_ManualDispatch_GetAPICallResult", "SteamAPI_SteamMatchmaking_v009", "SteamAPI_SteamFriends_v018", "SteamAPI_SteamUser_v023",
        "SteamAPI_SteamUtils_v011", "SteamAPI_SteamNetworkingMessages_SteamAPI_v002", "SteamAPI_SteamNetworkingUtils_SteamAPI_v004",
        "SteamAPI_ISteamMatchmaking_CreateLobby", "SteamAPI_ISteamMatchmaking_RequestLobbyList", "SteamAPI_ISteamMatchmaking_AddRequestLobbyListStringFilter",
        "SteamAPI_ISteamMatchmaking_AddRequestLobbyListDistanceFilter", "SteamAPI_ISteamMatchmaking_AddRequestLobbyListResultCountFilter",
        "SteamAPI_ISteamMatchmaking_GetLobbyByIndex", "SteamAPI_ISteamMatchmaking_JoinLobby", "SteamAPI_ISteamMatchmaking_LeaveLobby",
        "SteamAPI_ISteamMatchmaking_RequestLobbyData",
        "SteamAPI_ISteamMatchmaking_GetLobbyData", "SteamAPI_ISteamMatchmaking_SetLobbyData", "SteamAPI_ISteamMatchmaking_SetLobbyJoinable",
        "SteamAPI_ISteamMatchmaking_GetLobbyOwner", "SteamAPI_ISteamMatchmaking_GetNumLobbyMembers", "SteamAPI_ISteamMatchmaking_GetLobbyMemberByIndex",
        "SteamAPI_ISteamMatchmaking_InviteUserToLobby", "SteamAPI_ISteamFriends_ActivateGameOverlayInviteDialog", "SteamAPI_ISteamFriends_SetRichPresence",
        "SteamAPI_ISteamFriends_ClearRichPresence", "SteamAPI_ISteamFriends_GetPersonaName", "SteamAPI_ISteamFriends_GetFriendCount",
        "SteamAPI_ISteamFriends_GetFriendByIndex", "SteamAPI_ISteamFriends_GetFriendPersonaName", "SteamAPI_ISteamFriends_GetFriendPersonaState",
        "SteamAPI_ISteamUser_GetSteamID", "SteamAPI_ISteamUtils_IsOverlayEnabled", "SteamAPI_ISteamNetworkingUtils_InitRelayNetworkAccess",
        "SteamAPI_ISteamNetworkingMessages_SendMessageToUser", "SteamAPI_ISteamNetworkingMessages_ReceiveMessagesOnChannel",
        "SteamAPI_ISteamNetworkingMessages_AcceptSessionWithUser", "SteamAPI_ISteamNetworkingMessages_CloseSessionWithUser",
        "SteamAPI_SteamNetworkingMessage_t_Release",
    ];
}
