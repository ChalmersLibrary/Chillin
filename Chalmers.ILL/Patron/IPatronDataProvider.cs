using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Chalmers.ILL.Models;

namespace Chalmers.ILL.Patron
{
    public interface IPatronDataProvider
    {
        IList<SierraModel> GetPatrons(string query);
        SierraModel GetPatronInfoFromLibraryCardNumberOrPersonnummer(string barcode, string pnr);
        SierraModel GetPatronInfoFromSierraId(string sierraId);
    }
}
