using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;
using System.Linq;

namespace musicApp
{
    public class Playlist : INotifyPropertyChanged
    {
        private bool _isPinned;

        public event PropertyChangedEventHandler? PropertyChanged;

        public string Name { get; set; } = "";
        public string Description { get; set; } = "";
        
        [JsonIgnore]
        public ObservableCollection<Song> Tracks { get; set; } = new ObservableCollection<Song>();
        
        // For serialization - we'll store the file paths and reconstruct the tracks
        public List<string> TrackFilePaths { get; set; } = new List<string>();
        
        public DateTime CreatedDate { get; set; } = DateTime.Now;
        public DateTime LastModified { get; set; } = DateTime.Now;

        /// <summary>
        /// Whether the playlist is pinned (starred) in the list. Default is false.
        /// </summary>
        public bool IsPinned
        {
            get => _isPinned;
            set
            {
                if (_isPinned == value) return;
                _isPinned = value;
                OnPropertyChanged();
            }
        }

        private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }

        public Playlist()
        {
        }

        public Playlist(string name, string description = "")
        {
            Name = name;
            Description = description;
        }

        public void AddTrack(Song track)
        {
            if (!Tracks.Any(t => string.Equals(t.FilePath, track.FilePath, StringComparison.OrdinalIgnoreCase)))
            {
                Tracks.Add(track);
                TrackFilePaths.Add(track.FilePath);
                LastModified = DateTime.Now;
            }
        }

        public void RemoveTrack(Song track)
        {
            Tracks.Remove(track);
            // Paths match ignoring case everywhere else (AddTrack, ReconstructTracks); an ordinal Remove
            // left the path saved and the song came back on restart.
            int index = TrackFilePaths.FindIndex(p => string.Equals(p, track.FilePath, StringComparison.OrdinalIgnoreCase));
            if (index >= 0)
                TrackFilePaths.RemoveAt(index);
            LastModified = DateTime.Now;
        }

        public void Clear()
        {
            Tracks.Clear();
            TrackFilePaths.Clear();
            LastModified = DateTime.Now;
        }

        /// <summary>Fills <see cref="Tracks"/> from the saved paths. Paths with no song (an unplugged drive) stay saved.</summary>
        public void ReconstructTracks(IReadOnlyDictionary<string, Song> tracksByPath)
        {
            Tracks.Clear();
            foreach (var filePath in TrackFilePaths)
            {
                if (tracksByPath.TryGetValue(filePath, out var track))
                    Tracks.Add(track);
            }
        }

        public static Dictionary<string, Song> IndexByPath(IEnumerable<Song> songs)
        {
            var map = new Dictionary<string, Song>(StringComparer.OrdinalIgnoreCase);
            foreach (var song in songs)
                map.TryAdd(song.FilePath, song);
            return map;
        }
    }
} 