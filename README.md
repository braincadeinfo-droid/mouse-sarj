# Mouse Şarj

Mouse pilini menü çubuğunda (Mac) ya da görev çubuğunda (Windows) gösteren küçük uygulama.

- **Mouse pil yüzdesi bildiriyorsa** (Magic Mouse, Windows'ta çoğu Bluetooth LE mouse) gerçek yüzdeyi gösterir.
- **Bildirmiyorsa** (USB alıcılı, kalem pilli mouse'ların çoğu) kalan pili tahmin eder ve `~%62` gibi gösterir. Pili taktığınız tarihi bir kez girin.

Tahmin 180 günlük pil ömrüne dayanır (Microsoft'un Mobile Mouse 1850 için verdiği süre). Mouse'un hareket ettiği dakikalar pili hızlı, durduğu dakikalar yavaş düşürür. Günde 4 saat kullanım normal sayılır. Bu hız oranları varsayımdır, ölçüm değildir. Bilgisayar uykudayken mouse duruyor sayılır. Uygulama kapalıyken ya da mouse başka bilgisayardayken normal kullanım varsayılır.

## Tarayıcı (kurulum yok)

https://braincadeinfo-droid.github.io/mouse-sarj/

Kalan pili yalnızca takılma tarihinden tahmin eder. Web sayfası mouse kullanımını ve gerçek şarjı okuyamaz. Tarih yalnızca o tarayıcıda saklanır.

## Windows 10 / 11

1. [MouseSarj.exe dosyasını indirin](https://github.com/braincadeinfo-droid/mouse-sarj/releases/latest/download/MouseSarj.exe).
2. Çift tıklayıp açın. Kurulum gerekmez.

Program imzasız olduğu için Windows ilk açılışta uyarabilir: "Ek bilgi", sonra "Yine de çalıştır".
"Akıllı Uygulama Denetimi" engelliyorsa tek uygulamaya izin verilemez, tarayıcı sürümünü kullanın.

Pencereyi kapatınca program görev çubuğunun sağındaki simgede çalışmaya devam eder. Simge görünmüyorsa `^` okunun altındadır. Pencereyi geri açmak için simgeye tıklayın ya da `MouseSarj.exe` dosyasını yeniden açın.

Kendiniz derlemek isterseniz: ZIP'i ayıklayıp `build.bat` dosyasına çift tıklayın. Windows'un kendi derleyicisini kullanır.

## Mac (macOS 14 ve üstü)

Xcode ya da Command Line Tools gerekir.

```bash
zsh build.sh
open "Mouse Şarj.app"
```

Uygulamanın penceresi yoktur, sağ üstteki menü çubuğunda mouse simgesi olarak durur.
