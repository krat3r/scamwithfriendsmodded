using System;
using System.Collections.Generic;
using Mirror;
using Newtonsoft.Json;

namespace Hotline.Economy
{
    internal struct WalletHello : NetworkMessage { public int Protocol; }
    internal struct WalletUpdate : NetworkMessage { public string Json; }

    internal sealed class WalletView
    {
        public int Day;
        public double Heat;
        public bool Warned;
        public string Headline;
        public string LastEvent;
        public Dictionary<string, double> Prices;
        public Dictionary<string, double> Holdings;
        public Dictionary<string, string> Addresses;
        public string[] RecentActivity;
    }

    // The host owns the balance. Guests only receive snapshots and cannot submit balances.
    internal static class SharedWallet
    {
        private static bool serverRunning, clientRunning, requested;
        private static readonly Dictionary<int, NetworkConnectionToClient> subscribers = new Dictionary<int, NetworkConnectionToClient>();
        private static readonly List<int> disconnected = new List<int>();
        private static int sentRevision = -1;
        private static WalletView remote;
        public static int ViewRevision { get; private set; }
        public static bool IsGuest => NetworkClient.active && !NetworkServer.active;
        public static WalletView View => IsGuest ? remote : Capture(CryptoBank.Instance);

        public static WalletView Capture(CryptoBank bank) => bank == null ? null : new WalletView
        {
            Day = bank.Market.CurrentDay, Heat = bank.Heat.Value, Warned = bank.Heat.Warned,
            Headline = bank.Market.LastHeadline, LastEvent = bank.Heat.LastEvent,
            Prices = new Dictionary<string, double>(bank.Market.Prices),
            Holdings = new Dictionary<string, double>(bank.Wallet.Holdings)
            , Addresses = new Dictionary<string, string>(bank.Addresses), RecentActivity=CryptoPayouts.RecentEvents.ToArray()
        };

        public static void Init()
        {
            // Explicit serializers avoid requiring Mirror's build-time weaver for a mod DLL.
            Writer<WalletHello>.write = (writer, message) => writer.WriteInt(message.Protocol);
            Reader<WalletHello>.read = reader => new WalletHello { Protocol = reader.ReadInt() };
            Writer<WalletUpdate>.write = (writer, message) => writer.WriteString(message.Json);
            Reader<WalletUpdate>.read = reader => new WalletUpdate { Json = reader.ReadString() };
        }

        public static void Tick()
        {
            bool server = NetworkServer.active;
            bool client = NetworkClient.active;
            if (server && !serverRunning)
            {
                subscribers.Clear();
                sentRevision = -1;
                NetworkServer.RegisterHandler<WalletHello>(OnHello);
            }
            if (client && !clientRunning)
            {
                requested = false;
                remote = null;
                ViewRevision++;
                NetworkClient.RegisterHandler<WalletUpdate>(OnUpdate);
            }
            if (!client && clientRunning) { remote = null; requested = false; ViewRevision++; }
            serverRunning = server;
            clientRunning = client;
            if (client && !server && !requested && NetworkClient.isConnected && NetworkClient.connection.isAuthenticated)
            {
                requested = true;
                NetworkClient.Send(new WalletHello { Protocol = 1 });
            }
            var bank = CryptoBank.Instance;
            if (!server || bank == null || sentRevision == bank.Revision) return;
            sentRevision = bank.Revision;
            var message = new WalletUpdate { Json = JsonConvert.SerializeObject(Capture(bank)) };
            disconnected.Clear();
            foreach (var pair in subscribers)
            {
                if (!NetworkServer.connections.TryGetValue(pair.Key, out var current) || !ReferenceEquals(current, pair.Value))
                    disconnected.Add(pair.Key);
                else if (current.isAuthenticated) current.Send(message);
            }
            foreach (int id in disconnected) subscribers.Remove(id);
        }

        private static void OnHello(NetworkConnectionToClient connection, WalletHello message)
        {
            if (message.Protocol != 1 || CryptoBank.Instance == null) return;
            if (subscribers.TryGetValue(connection.connectionId, out var existing) && ReferenceEquals(existing, connection)) return;
            subscribers[connection.connectionId] = connection;
            connection.Send(new WalletUpdate { Json = JsonConvert.SerializeObject(Capture(CryptoBank.Instance)) });
        }

        private static void OnUpdate(WalletUpdate message)
        {
            if (NetworkServer.active || string.IsNullOrEmpty(message.Json) || message.Json.Length > 8192) return;
            try
            {
                var view = JsonConvert.DeserializeObject<WalletView>(message.Json);
                if (view?.Prices == null || view.Holdings == null) return;
                remote = view;
                ViewRevision++;
            }
            catch (JsonException e) { Mod.Log?.LogWarning("Wallet snapshot rejected: " + e.Message); }
        }
    }
}
