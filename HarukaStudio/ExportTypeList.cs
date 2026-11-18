using System;

namespace HarukaStudio
{
    [Flags]
    public enum ExportListType
    {
        None,
        MessagePack,
        XML,
        JSON = 4,
    }
}
