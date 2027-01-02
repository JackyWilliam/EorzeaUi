using EorzeaUi.Hosted;

namespace EorzeaUi.Windows;

// 换上新窗口时要用到的东西，建窗口的几处都要，放在一起传
internal sealed record InstallerKit(GameArt Art, QuickSearch Quick, Options Options, HostSkin Host, Heading Heading, Action Save);
