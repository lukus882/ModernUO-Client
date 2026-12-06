using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;

namespace ModernUoLauncher.Models;

public sealed class ShardEntry : INotifyPropertyChanged
{
    private string _name = "";
    private string _host = "";
    private string _portText = "2593";
    private int _port = 2593;

    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    public string Name
    {
        get => _name;
        set
        {
            if (_name == value) return;
            _name = value;
            Raise();
            Raise(nameof(DisplayName));
        }
    }

    public string Host
    {
        get => _host;
        set
        {
            if (_host == value) return;
            _host = value;
            Raise();
            Raise(nameof(DisplayAddress));
        }
    }

    public int Port
    {
        get => _port;
        set
        {
            if (_port == value) return;
            _port = value;
            _portText = value.ToString();
            Raise();
            Raise(nameof(PortText));
            Raise(nameof(DisplayAddress));
        }
    }

    [JsonIgnore]
    public string PortText
    {
        get => _portText;
        set
        {
            string text = value ?? "";
            if (_portText == text) return;
            _portText = text;
            Raise();

            if (int.TryParse(text, out int parsed) && parsed is >= 1 and <= 65535)
            {
                _port = parsed;
                Raise(nameof(Port));
                Raise(nameof(DisplayAddress));
            }
        }
    }

    [JsonIgnore]
    public string DisplayName => string.IsNullOrWhiteSpace(Name) ? "Untitled shard" : Name.Trim();

    [JsonIgnore]
    public string DisplayAddress =>
        string.IsNullOrWhiteSpace(Host)
            ? "No address yet"
            : $"{Host.Trim()}:{(_port is >= 1 and <= 65535 ? _port.ToString() : "?")}";

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Raise([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
