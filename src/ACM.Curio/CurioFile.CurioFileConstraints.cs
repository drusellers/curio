namespace ACM.Curio;

public partial class CurioFile
{

    class CurioFileConstraints
    {
        public static void ValidatePageNumber(CurioFile file, CurioPage page)
        {
            if (page.PageNumber < file.PageCount) return;

            throw new CurioException("Invalid Page Number");
        }

        public static void ValidatePageNumber(CurioFile file, PageNumber pageNumber)
        {
            // since we are 0 based
            if (pageNumber >= file.PageCount )
            {
                throw new CurioException("Page number is greater than page count.");
            }
            if (pageNumber < 0 )
            {
                throw new CurioException("Page number is a negative number.");
            }
        }

        public static void ValidatePageSize(CurioPage page)
        {
            if (page.MemoryLength == CurioPage.PageSize) return;

            throw new CurioException("Invalid Page Size");
        }

        public static void EnsureFileExists(FileInfo fi)
        {
            if (fi.Exists) return;

            using var stream = fi.Create();
            stream.Flush();
        }

        public static void EnsureValidFileLength(FileInfo fi)
        {
            var clean = fi.Length % CurioPage.PageSize == 0;

            if(!clean) throw new CurioException("CurioFileConstraints. File is not a clean number of DB pages.");
        }
    }
}
