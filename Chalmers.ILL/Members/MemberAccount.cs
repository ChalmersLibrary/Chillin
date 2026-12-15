using System.Collections.Generic;

namespace Chalmers.ILL.Members
{
    public class MemberAccount
    {
        public string Login { get; set; }
        public string PasswordHash { get; set; }
        public List<string> Roles { get; set; } = new List<string>();

        // Changed whenever the password is set (MemberClaims.NewStamp); a hash rewritten in a newer
        // format leaves it alone. Missing in older files, which reads as "".
        public string SecurityStamp { get; set; }
    }
}
