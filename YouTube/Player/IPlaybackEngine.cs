using System;
using System.IO;

namespace YouTube.Player
{
    /// <summary>
    /// What plays a video for PlayerController: a DirectShow graph (DirectShow.GraphPlayer, every Windows
    /// version) or a Media Foundation session (MediaFoundation.MfPlayer, Windows 7 and later).
    ///
    /// Used on the UI thread. The events can be raised on any thread.
    /// </summary>
    internal interface IPlaybackEngine : IDisposable
    {
        /// <summary>
        /// Position (100 ns). Reading it never waits; setting it seeks.
        /// </summary>
        long Position { get; set; }

        void Run();

        void Pause();

        /// <summary>
        /// Volume in hundredths of a decibel: -10000 (silence) to 0 (full)
        /// </summary>
        void SetVolume(int volume);

        /// <summary>
        /// Which renderer shows the video (diagnostics)
        /// </summary>
        string VideoRendererName { get; }

        /// <summary>
        /// What plays the video: the filters or the pipeline (diagnostics)
        /// </summary>
        string Description { get; }

        /// <summary>
        /// A read is waiting for data that isn't downloaded yet
        /// </summary>
        event EventHandler Starving;

        /// <summary>
        /// The engine reads the file in aligned blocks of this size, one after another, and only uses a
        /// block's samples once it has read the next block too (Media Foundation's MPEG-4 source: 256 KB).
        /// 1 for reads of just the samples.
        /// </summary>
        int ReadBlockSize { get; }

        /// <summary>
        /// The end of the video was reached
        /// </summary>
        event EventHandler Ended;

        /// <summary>
        /// Playback failed (a read failed, or a decoder or renderer error)
        /// </summary>
        event EventHandler<ErrorEventArgs> Error;

        /// <summary>
        /// The host window has a notification message for the engine (DirectShow graph events)
        /// </summary>
        void HandleNotify();

        // the video in the host window

        void SetVideoRect(int width, int height);

        /// <summary>
        /// True if the renderer draws the whole window itself (no background painting needed)
        /// </summary>
        bool PaintsWindow { get; }

        void Repaint(IntPtr hdc);

        void DisplayModeChanged();
    }
}
