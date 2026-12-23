// Глобальные псевдонимы: в проекте включён UseWindowsForms (нужен NotifyIcon для трея), и implicit usings
// приносят System.Windows.Forms, где тоже есть Application/MessageBox — WPF-именаmust быть явными.
global using Application = System.Windows.Application;
global using MessageBox = System.Windows.MessageBox;
