# Mouse Şarj

Mouse pilini menü çubuğunda (Mac) ya da görev çubuğunda (Windows) gösteren küçük uygulama.

- **Mouse pil yüzdesi bildiriyorsa** (Magic Mouse, Windows'ta çoğu Bluetooth LE mouse) gerçek yüzdeyi gösterir.
- **Bildirmiyorsa** (USB alıcılı, kalem pilli mouse'ların çoğu) pilin kaç gündür takılı olduğunu sayar. Pili değiştirince "Pili bugün değiştirdim" düğmesine basın. Tahmini yüzde göstermez.

## Windows 10 / 11

1. [MouseSarj.exe dosyasını indirin](https://github.com/braincadeinfo-droid/mouse-sarj/releases/latest/download/MouseSarj.exe).
2. Çift tıklayıp açın. Kurulum gerekmez.

Program imzasız olduğu için Windows ilk açılışta uyarabilir: "Ek bilgi", sonra "Yine de çalıştır".

Pencereyi kapatınca program görev çubuğunun sağındaki simgede çalışmaya devam eder. Simge görünmüyorsa `^` okunun altındadır. Pencereyi geri açmak için simgeye tıklayın ya da `MouseSarj.exe` dosyasını yeniden açın.

Kendiniz derlemek isterseniz: ZIP'i ayıklayıp `build.bat` dosyasına çift tıklayın. Windows'un kendi derleyicisini kullanır.

## Mac (macOS 14 ve üstü)

Xcode ya da Command Line Tools gerekir.

```bash
zsh build.sh
open "Mouse Şarj.app"
```

Uygulamanın penceresi yoktur, sağ üstteki menü çubuğunda mouse simgesi olarak durur.
