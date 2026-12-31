using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace InhousePhotos {
  internal static class Welcome {
    // Original, scalable library illustrations. The status check is a live
    // control layered on top, and is never baked into the artwork.
    static Brush Paint(string hex) {
      var color=(Color)ColorConverter.ConvertFromString("#"+hex);
      var brush=new SolidColorBrush(color);brush.Freeze();return brush;
    }

    internal static Image Illustration(bool folder) {
      var picture=new DrawingGroup();
      using(var ink=picture.Open()) {
        ink.DrawRectangle(Brushes.Transparent,null,new Rect(0,0,180,132));
        if(folder) {
          ink.DrawGeometry(Paint("7CACEF"),null,Geometry.Parse("M20 26 Q20 16 30 16 H66 Q71 16 75 21 L84 31 H150 Q160 31 160 41 V107 Q160 117 150 117 H30 Q20 117 20 107 Z"));
          ink.PushTransform(new RotateTransform(10,109,54));
          ink.DrawRoundedRectangle(Brushes.White,null,new Rect(70,10,76,81),7,7);
          ink.DrawRoundedRectangle(Paint("FFE4BF"),null,new Rect(76,16,64,61),4,4);
          ink.DrawEllipse(Paint("FF993B"),null,new Point(93,31),7,7);
          ink.DrawGeometry(Paint("FFAE58"),null,Geometry.Parse("M76 67 L111 37 Q115 33 119 37 L140 54 V77 H76 Z"));
          ink.Pop();
          ink.DrawGeometry(Paint("D3E3FD"),null,Geometry.Parse("M20 56 Q20 46 30 46 H150 Q160 46 160 56 V107 Q160 117 150 117 H30 Q20 117 20 107 Z"));
          ink.DrawRoundedRectangle(Paint("A7C7FA"),null,new Rect(34,60,32,6),3,3);
        } else {
          ink.DrawRoundedRectangle(Paint("A4C4F5"),null,new Rect(80,88,20,31),3,3);
          ink.DrawRoundedRectangle(Paint("4285E2"),null,new Rect(56,115,68,6),3,3);
          ink.DrawRoundedRectangle(Paint("466AA0"),null,new Rect(18,12,144,91),10,10);
          var display=new RectangleGeometry(new Rect(24,18,132,79),5,5);
          ink.PushClip(display);
          ink.DrawRectangle(Paint("D6E9FF"),null,new Rect(24,18,132,79));
          ink.DrawEllipse(Paint("FFB74B"),null,new Point(61,44),13,13);
          ink.DrawGeometry(Paint("8BB6F4"),null,Geometry.Parse("M24 86 Q42 56 66 62 Q84 67 105 87 L156 80 V97 H24 Z"));
          ink.DrawGeometry(Paint("4385E2"),null,Geometry.Parse("M44 98 Q70 88 99 57 Q118 37 135 49 L160 69 V102 Z"));
          ink.DrawGeometry(Paint("245DB4"),null,Geometry.Parse("M91 99 Q119 72 157 70 V99 Z"));
          ink.Pop();
        }
      }
      picture.Freeze();
      var result=new Image{Source=new DrawingImage(picture),Width=168,Height=124,HorizontalAlignment=HorizontalAlignment.Center};
      result.IsHitTestVisible=false;result.Focusable=false;
      return result;
    }

    internal static Image BackupIllustration() {
      var drawing=new DrawingGroup();
      using(var ink=drawing.Open()){
        ink.DrawRectangle(Brushes.Transparent,null,new Rect(0,0,180,132));
        ink.PushTransform(new RotateTransform(-9,69,53));
        ink.DrawRoundedRectangle(Paint("FFE6C3"),null,new Rect(25,12,87,95),8,8);
        var print=new RectangleGeometry(new Rect(32,19,73,70),4,4);
        ink.PushClip(print);
        ink.DrawRectangle(Paint("FFCB80"),null,new Rect(32,19,73,70));
        ink.DrawEllipse(Paint("FFF3CE"),null,new Point(51,39),9,9);
        ink.DrawGeometry(Paint("FF9234"),null,Geometry.Parse("M32 83 L60 54 Q63 51 66 54 L106 86 V90 H32 Z"));
        ink.DrawGeometry(Paint("E76E10"),null,Geometry.Parse("M50 90 L86 42 Q89 38 94 42 L108 56 V91 H50 Z"));
        ink.Pop();ink.Pop();
        ink.DrawRoundedRectangle(Paint("D3E3FD"),null,new Rect(69,56,96,62),9,9);
        ink.DrawRoundedRectangle(Paint("4285E2"),null,new Rect(74,61,86,52),6,6);
        ink.DrawRoundedRectangle(Paint("245DB4"),null,new Rect(74,94,86,19),6,6);
        ink.DrawRoundedRectangle(Paint("A7C7FA"),null,new Rect(82,102,23,3),1.5,1.5);
        ink.DrawEllipse(Paint("C4EED0"),null,new Point(149,103),3,3);
      }
      drawing.Freeze();
      return new Image{Source=new DrawingImage(drawing),Width=168,Height=124,HorizontalAlignment=HorizontalAlignment.Center,IsHitTestVisible=false};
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
