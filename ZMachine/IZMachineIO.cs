using System;
using System.IO;
using System.Threading;

namespace ZMachine
{
	[Flags]
	public enum TextStyle
	{
		Roman = 0,
		Reverse = 1,
		Bold = 2,
		Italic = 4,
		FixedPitch = 8
	}

	public interface IZMachineIO
	{
		void Print(string s);
		string Read(int max);
		char ReadChar(CancellationToken token);
		void SetCursor(ushort line, ushort column);
		void SetWindow(ushort window);
		void EraseWindow(ushort window);
		void BufferMode(bool buffer);
		void SplitWindow(ushort lines);
		void ShowStatus(string location, ushort score, ushort turns, bool useTime);
		void SetTextStyle(TextStyle textStyle);
		bool Save(Stream stream);
		Stream Restore();
		void SetColor(ZColor foreground, ZColor background);
		void SoundEffect(ushort number);
		void Quit();

        bool StatusLineAvailable {  get; }
        bool ScreenSplitAvailable { get; }
        bool VariablePitchAvailable { get; }
        bool ColoursAvailable { get; }
        bool PictureDisplayAvailable { get; }
        bool BoldfaceAvailable { get; }
        bool ItalicAvailable { get; }
        bool FixedSpaceAvailable { get; }
        bool SoundAvailable { get; }
        bool TimedInputAvailable { get; }
        byte WidthChars { get; }
        ushort WidthUnits { get; }
        byte HeightChars { get; }
        ushort HeightUnits { get; }
		ushort CurrentX { get; }
		ushort CurrentY { get; }
        byte FontHeight { get; }
        byte FontWidth { get; }
        byte DefaultForeground { get; }
        byte DefaultBackground { get; }

        event EventHandler SizeChanged;
    }
}
