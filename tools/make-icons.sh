#!/bin/sh
# Builds YouTube/Assets/Icons/{96,120} from the original image resources.
#
#  - 96:  single icons, cut from the sprite sheets or copied as they are
#  - 120: 1.25x drafts made with bicubic resampling, unless a hand-made version exists in
#         tools/icons120 (same file name), which is copied instead
#
# Every PNG gets DPI metadata matching its set (96 or 120), so WPF shows both sets at the
# same size in DIPs and the 120 set maps 1:1 to device pixels at 120 DPI.
#
# Requires ImageMagick 7 (magick). Run from the repository root: sh tools/make-icons.sh

set -e

SRC=tools/icon-sources # the original PNGs of the WinForms version
PNGOPT="-define png:exclude-chunk=date,time,tEXt,zTXt,iTXt,gAMA,cHRM,iCCP,sRGB,bKGD"
OUT=YouTube/Assets/Icons
HAND=tools/icons120

mkdir -p "$OUT/96" "$OUT/120"
rm -f "$OUT/96/"*.png "$OUT/120/"*.png

save96() { # <magick input args...> <name>
	name=$1; shift
	magick "$@" +repage -units PixelsPerInch -density 96 $PNGOPT "PNG32:$OUT/96/$name.png"
}

copy() { # <source file> [name]
	name=${2:-$(basename "$1" .png)}
	save96 "$name" "$1"
}

crop() { # <sprite> <w> <h> <x> <y> <name>
	save96 "$6" "$1" -crop "$2x$3+$4+$5"
}

# Header buttons (light and dark), logos
for f in BackLight BackDark DownloadsLight DownloadsDark SettingsLight SettingsDark \
	BrowseToWatch WatchToBrowse WatchVideoLarge WatchVideoNormal BrowseHeaderLogo WatchHeaderLogo About_logo; do
	copy "$SRC/Resources/$f.png"
done

# Player controls
for f in PlayerPlay PlayerPause PlayerPrev PlayerNext PlayerMute PlayerVolumeMax PlayerVolumeMed PlayerVolumeMin \
	PlayerLarge PlayerNormal PlayerFullscreen PlayerExitFullscreen 	SeekBarThumb_Normal SeekBarThumb_Hover SeekBarThumb_Pressed; do
	copy "$SRC/Resources/$f.png"
done

# Icons drawn for this version: guide playlists, Play all (the 120 DPI ones are hand-made, in tools/icons120)
for f in FeedPlaylist FeedPlaylist_Selected ButtonPlay ButtonPlay_Hover; do
	copy "$SRC/Res/$f.png"
done

# Thumbnail overlay and video cover
for f in ThumbPlay ThumbQueue ThumbRemove ThumbDownload PlayerThumbPlay PlayerThumbReplay PlayerLoadingShade nothumb \
	DescriptionSeparator; do
	copy "$SRC/Res/$f.png"
done

# Action buttons: 16x16, columns normal / hover / selected
y=0
for n in Add Download Favorite Subscribe; do
	crop "$SRC/Res/ButtonIcons.png" 16 16 0 $y "Button$n"
	crop "$SRC/Res/ButtonIcons.png" 16 16 16 $y "Button${n}_Hover"
	crop "$SRC/Res/ButtonIcons.png" 16 16 32 $y "Button${n}_Selected"
	y=$((y + 16))
done

# Guide feed icons: 16x16 at the top of 20 px rows, columns normal / - / selected
y=0
for n in Channel Favorites Downloads Music Film Pets Gadgets Travel Comedy Trending History; do
	crop "$SRC/Res/FeedIcons.png" 16 16 0 $y "Feed$n"
	crop "$SRC/Res/FeedIcons.png" 16 16 32 $y "Feed${n}_Selected"
	y=$((y + 20))
done

# 120 DPI set
for f in "$OUT/96/"*.png; do
	name=$(basename "$f")
	if [ -f "$HAND/$name" ]; then
		magick "$HAND/$name" -units PixelsPerInch -density 120 $PNGOPT "PNG32:$OUT/120/$name"
	else
		magick "$f" -filter Catrom -resize 125% -units PixelsPerInch -density 120 $PNGOPT "PNG32:$OUT/120/$name"
	fi
done

echo "Icons written to $OUT"
