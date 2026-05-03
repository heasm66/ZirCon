using System.IO;
using ZMachine;

namespace ZirCon
{
	class Program
	{
		static void Main(string[] args)
		{
            ZMachine.ZMachine zMachine = new ZMachine.ZMachine(new ConsoleIO(args[0]));

			
			FileStream fs = File.OpenRead(args[0]);
			zMachine.LoadFile(fs);
			zMachine.Run();
		}
	}
}
