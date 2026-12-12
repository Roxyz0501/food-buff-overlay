using Advanced_Combat_Tracker;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace FoodBuffOverlay
{
    internal sealed class FfxivDataSource
    {
        private const ushort WellFedStatusId = 48;
        private object repository;
        private MethodInfo getPlayerId;
        private MethodInfo getCombatants;
        private MethodInfo getServerTimestamp;
        private readonly NumericMember actorId = new NumericMember("ID");
        private readonly NumericMember actorType = new NumericMember("type");
        private readonly NumericMember partyType = new NumericMember("PartyType");
        private readonly NumericMember buffId = new NumericMember("BuffID");

        public string LastError { get; private set; }
        public string LastErrorKey { get; private set; }
        public uint CurrentPlayerId { get; private set; }

        private MethodInfo territory, resources;
        private IDictionary<uint,string> duties;
        public bool InDuty { get; private set; }
        public readonly List<Tuple<uint,string,FoodBuffState>> Party = new List<Tuple<uint,string,FoodBuffState>>();

        public FoodBuffState Read(int warningMinutes, bool checkDuty, bool checkParty, bool partyDutyOnly)
        {
            Party.Clear(); InDuty = false;
            if (repository == null && !TryConnect()) return FoodBuffState.Unavailable();
            try
            {
                var playerId = Convert.ToUInt32(getPlayerId.Invoke(repository, null));
                CurrentPlayerId = playerId;
                if (playerId == 0) return FoodBuffState.Unavailable();
                var combatants = getCombatants.Invoke(repository, null) as IEnumerable;
                if (combatants == null) return FoodBuffState.Unavailable();

                if ((checkDuty || (checkParty && partyDutyOnly)) && resources != null && territory != null)
                {
                    if (duties == null)
                    {
                        var key = Enum.Parse(resources.GetParameters()[0].ParameterType, "ZoneList_EN");
                        duties = resources.Invoke(repository, new[] {key}) as IDictionary<uint,string>;
                    }
                    InDuty = duties != null && duties.ContainsKey(Convert.ToUInt32(territory.Invoke(repository, null)));
                }
                checkParty &= !partyDutyOnly || InDuty;
                DateTime? serverTime = null;
                object player = null;
                foreach (var combatant in combatants)
                {
                    if (combatant == null) continue;
                    var id = actorId.Read(combatant);
                    if (id == playerId)
                    {
                        player = combatant;
                        if (!checkParty) break;
                    }
                    else if (checkParty && actorType.Read(combatant) == 1 && partyType.Read(combatant) == 1)
                        Party.Add(Tuple.Create(id, Convert.ToString(ReadMember(combatant, "Name")), BuffState(combatant, warningMinutes, ref serverTime)));
                }
                if (player == null) { Party.Clear(); return FoodBuffState.Unavailable(); }
                var own = BuffState(player, warningMinutes, ref serverTime);
                if (Party.Count > 0) Party.Insert(0, Tuple.Create(playerId, Convert.ToString(ReadMember(player,"Name")), own));
                LastError = LastErrorKey = null;
                return own;
            }
            catch (Exception ex)
            {
                Party.Clear(); InDuty = false; LastError = ex.GetBaseException().Message; LastErrorKey = null;
                repository = null; CurrentPlayerId = 0;
                return FoodBuffState.Unavailable();
            }
        }

        private FoodBuffState BuffState(object player, int warningMinutes, ref DateTime? serverTime)
        {
            var buffs = ReadMember(player, "NetworkBuffs") as IEnumerable;
            if (buffs == null) return FoodBuffState.Unavailable();
            foreach (var buff in buffs)
            {
                if (buff == null || buffId.Read(buff) != WellFedStatusId) continue;
                // All members in this poll share the same server clock sample.
                if (!serverTime.HasValue) serverTime = ServerNow();
                var duration = Convert.ToDouble(ReadMember(buff, "Duration"));
                var timestampValue = ReadMember(buff, "Timestamp");
                var timestamp = timestampValue is DateTime ? (DateTime)timestampValue : DateTime.Now;
                var elapsed = serverTime.Value - timestamp;
                // Some plugin builds expose an unspecified DateTime kind. Large skew means the
                // duration is already the best available remaining-time value.
                var remaining = Math.Abs(elapsed.TotalHours) > 24
                    ? TimeSpan.FromSeconds(duration)
                    : TimeSpan.FromSeconds(duration) - elapsed;
                return remaining > TimeSpan.Zero
                    ? FoodBuffState.FromRemaining(remaining, warningMinutes)
                    : FoodBuffState.Missing();
            }
            return FoodBuffState.Missing();
        }

        private bool TryConnect()
        {
            try
            {
                var plugin = ActGlobals.oFormActMain.ActPlugins.Select(p => p.pluginObj)
                    .FirstOrDefault(p => p != null && p.GetType().FullName == "FFXIV_ACT_Plugin.FFXIV_ACT_Plugin");
                if (plugin == null) { LastError = null; LastErrorKey = "FfxivPluginMissing"; return false; }
                repository = plugin.GetType().GetProperty("DataRepository")?.GetValue(plugin, null);
                if (repository == null) { LastError = null; LastErrorKey = "RepositoryNotReady"; return false; }
                var type = repository.GetType().GetInterfaces()
                    .FirstOrDefault(x => x.FullName == "FFXIV_ACT_Plugin.Common.IDataRepository") ?? repository.GetType();
                duties = null;
                resources = type.GetMethod("GetResourceDictionary"); territory = type.GetMethod("GetCurrentTerritoryID");
                getPlayerId = type.GetMethod("GetCurrentPlayerID");
                getCombatants = type.GetMethod("GetCombatantList");
                getServerTimestamp = type.GetMethod("GetServerTimestamp");
                if (getPlayerId == null || getCombatants == null)
                {
                    LastError = null; LastErrorKey = "DataApiMissing"; repository = null; return false;
                }
                LastError = null;
                LastErrorKey = null;
                return true;
            }
            catch (Exception ex)
            {
                LastError = ex.GetBaseException().Message;
                LastErrorKey = null;
                repository = null;
                CurrentPlayerId = 0;
                return false;
            }
        }

        private DateTime ServerNow()
        {
            if (getServerTimestamp == null) return DateTime.Now;
            try
            {
                var value = getServerTimestamp.Invoke(repository, null);
                var timestamp = value is DateTime ? (DateTime)value : DateTime.Now;
                return timestamp == default(DateTime) ? DateTime.Now : timestamp;
            }
            catch { return DateTime.Now; }
        }

        // Cache just the last runtime type for each hot member. Plugin reloads can change its type.
        private sealed class NumericMember
        {
            private readonly string name;
            private Type type;
            private PropertyInfo property;
            private FieldInfo field;

            public NumericMember(string name) { this.name = name; }

            public uint Read(object instance)
            {
                var actual = instance.GetType();
                if (type != actual)
                {
                    const BindingFlags flags = BindingFlags.Public | BindingFlags.Instance;
                    type = null;
                    property = actual.GetProperty(name, flags);
                    field = property == null ? actual.GetField(name, flags) : null;
                    if (property == null && field == null) throw new MissingMemberException(actual.FullName, name);
                    type = actual;
                }
                return Convert.ToUInt32(property != null ? property.GetValue(instance, null) : field.GetValue(instance));
            }
        }

        private static object ReadMember(object value, string name)
        {
            var type = value.GetType();
            var property = type.GetProperty(name, BindingFlags.Public | BindingFlags.Instance);
            if (property != null) return property.GetValue(value, null);
            var field = type.GetField(name, BindingFlags.Public | BindingFlags.Instance);
            if (field != null) return field.GetValue(value);
            throw new MissingMemberException(type.FullName, name);
        }
    }
}
