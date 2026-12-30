using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace InhousePhotos {
  // Sample artwork only appears before setup, never as the user's library.
  internal static class Welcome {
    internal static Grid Prints(double height) {
      var strip=new Grid{Height=height,Margin=new Thickness(0,0,0,24)};
      AutomationProperties.SetName(strip,"Fotos de ejemplo");
      BitmapFrame sheet;
      using(var file=typeof(Welcome).Assembly.GetManifestResourceStream("InhousePhotos.Recuerdos.jpg")) {
        if(file==null)return strip;
        sheet=BitmapFrame.Create(file,BitmapCreateOptions.None,BitmapCacheOption.OnLoad);
      }
      var side=Math.Min(sheet.PixelWidth,sheet.PixelHeight)/3;
      foreach(var index in new[]{0,1,4,2}) {
        var photo=new CroppedBitmap(sheet,new Int32Rect(index%3*side+4,index/3*side+4,side-8,side-8));
        photo.Freeze();
        var cell=new Border{CornerRadius=new CornerRadius(20),Background=new ImageBrush(photo){Stretch=Stretch.UniformToFill}};
        if(strip.ColumnDefinitions.Count>0)cell.Margin=new Thickness(8,0,0,0);
        Grid.SetColumn(cell,strip.ColumnDefinitions.Count);
        strip.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(index==4?1.35:1,GridUnitType.Star)});
        strip.Children.Add(cell);
      }
      return strip;
    }

    // Use a new child of the selected destination. In particular never change
    // the ACLs of a user's photo folder or of an entire drive.
    internal static string Destination(string selected) {
      if(String.IsNullOrWhiteSpace(selected)||!Path.IsPathRooted(selected)||selected.StartsWith(@"\\")||!Directory.Exists(selected))
        throw new IOException("Elige una carpeta o unidad local disponible.");
      var parent=Path.GetFullPath(selected);
      Backend.RejectLinks(parent);
      var root=Path.GetPathRoot(parent);
      var drive=new DriveInfo(root);
      if(!drive.IsReady||drive.DriveType!=DriveType.Fixed)
        throw new IOException("Elige un disco fijo local para que la biblioteca esté disponible al iniciar Windows.");
      if(drive.AvailableFreeSpace<10L*1024*1024*1024)
        throw new IOException("Necesitas al menos 10 GB libres. Elige otra unidad.");
      var target=Path.Combine(parent,"Inhouse Photos Library");
      if(Directory.Exists(target)||File.Exists(target))
        throw new IOException("Ya existe «Inhouse Photos Library» aquí. Conecta esa biblioteca o elige otra ubicación.");
      Backend.RejectLinks(target);
      return target;
    }
  }
}
