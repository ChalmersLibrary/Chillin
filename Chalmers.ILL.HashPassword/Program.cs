using Chalmers.ILL.Members;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;

if (args.Length != 1 || string.IsNullOrEmpty(args[0]))
{
    Console.Error.WriteLine("Usage: dotnet run --project Chalmers.ILL.HashPassword -- <password>");
    Console.Error.WriteLine("Prints a PasswordHash value ready to paste into members.json.");
    return 1;
}

// The app's own hasher (MemberPasswords), so a hash made here always verifies there.
Console.WriteLine(MemberPasswords.Hasher.HashPassword(new MemberAccount(), args[0]));
return 0;
