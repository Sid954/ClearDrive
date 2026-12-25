global using System;
global using System.Collections.Generic;
global using System.Collections.ObjectModel;
global using System.ComponentModel;
global using System.Diagnostics;
global using System.IO;
global using System.Linq;
global using System.Runtime.CompilerServices;
global using System.Threading;
global using System.Threading.Tasks;
global using System.Windows;
global using System.Windows.Controls;
global using System.Windows.Data;
global using System.Windows.Input;
global using System.Windows.Media;
// Only Ellipse is needed from System.Windows.Shapes; importing the whole namespace would
// make `Path` ambiguous with System.IO.Path in every file.
global using Ellipse = System.Windows.Shapes.Ellipse;
global using Path = System.IO.Path;
global using ClearDrive.Core;
