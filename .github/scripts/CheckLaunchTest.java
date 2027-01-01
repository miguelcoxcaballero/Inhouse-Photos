import java.awt.Color;
import java.awt.Graphics2D;
import java.awt.image.BufferedImage;

class CheckLaunchTest {
    private static void expect(BufferedImage image, CheckLaunch.Frame frame) {
        CheckLaunch.Frame result = CheckLaunch.classify(image);
        if (result != frame) throw new AssertionError("Expected " + frame + " but saw " + result);
    }

    public static void main(String[] args) {
        BufferedImage image = new BufferedImage(360, 760, BufferedImage.TYPE_INT_RGB);
        Graphics2D g = image.createGraphics();
        try {
            for (boolean night : new boolean[]{false, true}) {
                g.setColor(night ? Color.BLACK : Color.WHITE);
                g.fillRect(0, 0, 360, 760);
                g.setColor(Color.GRAY);
                g.fillRoundRect(120, 743, 120, 5, 5, 5);
                expect(image, CheckLaunch.Frame.BLANK);
                g.setColor(night ? new Color(0x191919) : new Color(0xefefef));
                for (int x = 0; x < 360; x += 120) {
                    for (int y = 116; y < 720; y += 120) g.fillRect(x, y, 118, 118);
                }
                expect(image, CheckLaunch.Frame.OBSCURED);
                g.setColor(new Color(0xff8417));
                g.fillRect(18, 45, 24, 21);
                expect(image, CheckLaunch.Frame.LOADING);
            }
            g.setColor(Color.WHITE);
            g.fillRect(0, 0, 360, 760);
            g.setColor(new Color(0x0b57d0));
            g.fillRoundRect(30, 430, 300, 54, 50, 50);
            expect(image, CheckLaunch.Frame.OBSCURED);
            g.setColor(new Color(0xff8417));
            g.fillRect(156, 265, 48, 48);
            expect(image, CheckLaunch.Frame.CONTENT);
            // Pixel Launcher ANR covering a real sign-in screen.
            g.setColor(new Color(0, 0, 0, 150));
            g.fillRect(0, 0, 360, 760);
            g.setColor(Color.WHITE);
            g.fillRoundRect(24, 308, 312, 144, 30, 30);
            g.setColor(Color.DARK_GRAY);
            g.drawString("Pixel Launcher isn't responding", 50, 340);
            expect(image, CheckLaunch.Frame.OBSCURED);
        } finally {
            g.dispose();
        }
    }
}
