using System;
using airimayor.Agent;
using Colossal.Serialization.Entities;
using Game;
using Game.PSI;
using Game.SceneFlow;
using UnityEngine.Scripting;

namespace airimayor.Host
{
    public sealed partial class ConversationSaveSystem : GameSystemBase, IDefaultSerializable
    {
        private const int Format = 1;
        private Guid m_City;
        private SavePosition m_Pending;

        internal sealed class SavePosition
        {
            internal string Version;
            internal string Parent;
            internal string Chat;
            internal string Checkpoint;
            internal string Name;
        }

        internal Guid City
        {
            get
            {
                if (m_City == Guid.Empty)
                {
                    Guid native = Telemetry.GetCurrentSession();
                    m_City = native == Guid.Empty ? Guid.NewGuid() : native;
                }
                return m_City;
            }
        }

        internal SavePosition Loaded { get; private set; }
        internal SavePosition Current { get; private set; }
        internal Func<(string Chat, string Checkpoint)> Capture { get; set; }
        private string m_SaveName;

        [Preserve]
        protected override void OnCreate()
        {
            base.OnCreate();
            GameManager.instance.onGameSaveLoad += OnSaveLoad;
        }

        [Preserve]
        protected override void OnDestroy()
        {
            GameManager.instance.onGameSaveLoad -= OnSaveLoad;
            base.OnDestroy();
        }

        [Preserve]
        protected override void OnGamePreload(Purpose purpose, GameMode mode)
        {
            base.OnGamePreload(purpose, mode);
            Reset();
        }

        [Preserve]
        protected override void OnUpdate()
        {
        }

        public void SetDefaults(Context context) => Reset();

        public void Serialize<TWriter>(TWriter writer) where TWriter : IWriter
        {
            var active = Capture?.Invoke() ?? default;
            m_Pending = new SavePosition
            {
                Version = ConversationStore.NewId(), Parent = Current?.Version, Chat = active.Chat,
                Checkpoint = active.Checkpoint, Name = m_SaveName
            };
            writer.Write(Format);
            writer.Write(City.ToString("N"));
            writer.Write(m_Pending.Version);
            writer.Write(m_Pending.Parent ?? "");
            writer.Write(m_Pending.Chat ?? "");
            writer.Write(m_Pending.Checkpoint ?? "");
            writer.Write(m_Pending.Name ?? "");
        }

        public void Deserialize<TReader>(TReader reader) where TReader : IReader
        {
            reader.Read(out int format);
            if (format != Format) return;
            reader.Read(out string city);
            reader.Read(out string version);
            reader.Read(out string parent);
            reader.Read(out string chat);
            reader.Read(out string checkpoint);
            reader.Read(out string name);
            if (!Guid.TryParseExact(city, "N", out Guid cityId) || !Guid.TryParseExact(version, "N", out _))
                return;
            m_City = cityId;
            Loaded = Current = new SavePosition
            {
                Version = version, Parent = Id(parent), Chat = Id(chat), Checkpoint = Id(checkpoint), Name = name
            };
        }

        private void OnSaveLoad(string name, string preview, bool starting, bool success)
        {
            if (starting)
            {
                m_SaveName = name;
                m_Pending = null;
                return;
            }
            if (success && m_Pending != null && name == m_SaveName)
                Current = m_Pending;
            m_Pending = null;
        }

        private static string Id(string value) => Guid.TryParseExact(value, "N", out _) ? value : null;

        private void Reset()
        {
            m_City = Guid.Empty;
            Loaded = Current = m_Pending = null;
            m_SaveName = null;
        }
    }
}
