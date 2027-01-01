import java.awt.image.BufferedImage;
import java.io.File;
import javax.imageio.ImageIO;

// Android status icons and the navigation pill do not count as app content.
class CheckLaunch {
    enum Frame { BLANK, OBSCURED, LOADING, CONTENT }

    static Frame classify(BufferedImage screen) {
        int samples = 0, bright = 0, dark = 0, low = 255, high = 0;
        int width = screen.getWidth(), height = screen.getHeight();
        for (int y = height / 10; y < height * 9 / 10; y += 3) {
            for (int x = 4; x < width - 4; x += 3) {
                int rgb = screen.getRGB(x, y);
                int intensity = (((rgb >> 16) & 255) + ((rgb >> 8) & 255) + (rgb & 255)) / 3;
                low = Math.min(low, intensity);
                high = Math.max(high, intensity);
                if (intensity >= 40) bright++;
                if (intensity < 215) dark++;
                samples++;
            }
        }
        if (high - low < 12) return Frame.BLANK;
        // This scenario starts without credentials. A dialog from an
        // unresponsive launcher also has high contrast, even on a blank
        // activity. Require both the undimmed mark and the pairing action.
        int mark = 0, action = 0;
        for (int y = height / 5; y < height * 4 / 5; y += 3) {
            for (int x = width / 5; x < width * 4 / 5; x += 3) {
                int rgb = screen.getRGB(x, y);
                int red = (rgb >> 16) & 255, green = (rgb >> 8) & 255, blue = rgb & 255;
                if (y < height / 2 && red > 230 && green > 95 && green < 165 && blue < 70) mark++;
                if (y > height / 2 && red < 110 && green < 165 && blue > 177) action++;
            }
        }
        if (mark > samples / 1000 && action > samples / 100) return Frame.CONTENT;

        // The first frame has deliberately low contrast tiles. Look for the
        // tilted orange print above the sampled grid, outside the status bar.
        // A white or black rectangle with only a system bar must still fail.
        int logo = 0, tiles = 0;
        for (int y = height / 18; y < height / 7; y += 2) {
            for (int x = 0; x < width / 4; x += 2) {
                int rgb = screen.getRGB(x, y);
                int red = (rgb >> 16) & 255, green = (rgb >> 8) & 255, blue = rgb & 255;
                if (red > 230 && green > 95 && green < 165 && blue < 70) logo++;
            }
        }
        for (int y = height / 10; y < height * 9 / 10; y += 3) {
            for (int x = 4; x < width - 4; x += 3) {
                int rgb = screen.getRGB(x, y);
                int intensity = (((rgb >> 16) & 255) + ((rgb >> 8) & 255) + (rgb & 255)) / 3;
                int difference = bright > dark ? high - intensity : intensity - low;
                if (difference >= 8 && difference <= 40) tiles++;
            }
        }
        return logo > Math.max(8, width * height / 20000) && tiles > samples / 4 ? Frame.LOADING : Frame.OBSCURED;
    }

    public static void main(String[] screenshots) throws Exception {
        for (String name : screenshots) {
            File file = new File(name);
            BufferedImage screen = ImageIO.read(file);
            if (screen == null || screen.getWidth() < 320 || screen.getHeight() < 480) {
                throw new IllegalStateException("Invalid device screenshot");
            }
            Frame frame = classify(screen);
            System.out.printf("%s app frame: %s%n", file.getName(), frame);
            if (frame == Frame.OBSCURED) {
                throw new IllegalStateException("Photos is obscured or the pairing screen is missing");
            }
            if (file.getName().startsWith("previous-")) continue;
            if (frame == Frame.BLANK) throw new IllegalStateException("No content in the app on launch");
            if (file.getName().endsWith("-visible.png") && frame != Frame.CONTENT) {
                throw new IllegalStateException("Still showing the loading grid after launch");
            }
        }
    }
}
