#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more
 * information, see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using BeaconLib;

namespace OpenRA.Mods.RA2.Widgets.Logic
{
	sealed class RA2LobbyDiscovery : IDisposable
	{
		// Keep a burst of chat in each announcement, within one UDP datagram even with JSON escaping.
		const int MessageHistory = 32;
		const int MaxAnnouncementLength = 32768;
		internal sealed class Message
		{
			public int Sequence { get; set; }
			public string Text { get; set; }
		}

		internal sealed class Peer
		{
			public string Id { get; set; }
			public string Mod { get; set; }
			public string Version { get; set; }
			public string ContentHash { get; set; }
			public string Name { get; set; }
			public Message[] Messages { get; set; } = Array.Empty<Message>();
		}

		readonly Beacon beacon;
		readonly Probe probe;
		readonly UdpClient reservation;
		readonly Peer local;
		Peer[] peers = Array.Empty<Peer>();
		int sequence;
		internal string Error { get; private set; }
		internal IEnumerable<Peer> Peers => new[] { local }.Concat(System.Threading.Volatile.Read(ref peers).Where(p => p.Id != local.Id));

		internal RA2LobbyDiscovery(ModData modData) : this(new Peer
		{
			Id = Guid.NewGuid().ToString(), Mod = modData.Manifest.Id,
			Version = modData.Manifest.Metadata.Version, ContentHash = modData.Integrity.Value.ContentHash,
			Name = Settings.SanitizedPlayerName(Game.Settings.Player.Name)
		}) { }

		internal RA2LobbyDiscovery(Peer participant)
		{
			local = participant;
			try
			{
				// BeaconLib identifies participants by address and advertised port, including on one PC.
				reservation = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
				beacon = new Beacon("OpenRA2Lobby", (ushort)((IPEndPoint)reservation.Client.LocalEndPoint).Port);
				Publish();
				beacon.Start();
				probe = new Probe("OpenRA2Lobby");
				probe.BeaconsUpdated += locations => System.Threading.Volatile.Write(ref peers,
					locations.Take(128).Select(l => Parse(l.Data, local.Mod, local.Version, local.ContentHash)).Where(p => p != null).ToArray());
				probe.Start();
			}
			catch (Exception ex)
			{
				Error = "LAN lobby discovery unavailable.";
				OpenRA.Log.Write("debug", "RA2 LAN lobby: " + ex.Message);
				probe?.Dispose();
				beacon?.Dispose();
				reservation?.Dispose();
			}
		}

		internal static Peer Parse(string data, string mod, string version, string hash)
		{
			if (string.IsNullOrEmpty(data) || data.Length > MaxAnnouncementLength)
				return null;
			try
			{
				var peer = JsonSerializer.Deserialize<Peer>(data);
				if (peer == null || !Guid.TryParse(peer.Id, out _) || peer.Mod != mod || peer.Version != version ||
					!string.Equals(peer.ContentHash, hash, StringComparison.OrdinalIgnoreCase) ||
					string.IsNullOrWhiteSpace(peer.Name) || peer.Name.Length > 32 || peer.Name.Any(char.IsControl) ||
					peer.Messages == null || peer.Messages.Length > MessageHistory ||
					peer.Messages.Any(m => m == null || m.Sequence <= 0 || string.IsNullOrWhiteSpace(m.Text) || m.Text.Length > 160 || m.Text.Any(char.IsControl)))
					return null;
				return peer;
			}
			catch (JsonException) { return null; }
		}

		internal void Rename(string name)
		{
			local.Name = Settings.SanitizedPlayerName(name);
			Publish();
		}

		internal void Send(string text)
		{
			text = new string(text.Where(c => !char.IsControl(c)).Take(160).ToArray()).Trim();
			if (text.Length == 0 || Error != null)
				return;
			local.Messages = local.Messages.Append(new Message { Sequence = ++sequence, Text = text }).TakeLast(MessageHistory).ToArray();
			Publish();
		}

		void Publish()
		{
			if (beacon != null && Error == null)
				beacon.BeaconData = JsonSerializer.Serialize(local);
		}

		public void Dispose()
		{
			probe?.Dispose();
			beacon?.Dispose();
			reservation?.Dispose();
		}
	}
}
