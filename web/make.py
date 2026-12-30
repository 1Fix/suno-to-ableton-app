"""Puts the app's wording (src/options.txt) into page.html, which makes one small web page that needs nothing else."""
import os

here = os.path.dirname(os.path.abspath(__file__))


def page():
    with open(os.path.join(here, "page.html"), encoding="utf-8") as p, open(os.path.join(here, "..", "src", "options.txt"), encoding="utf-8") as o:
        return p.read().replace("@OPTIONS@", o.read().strip())


if __name__ == "__main__":
    with open(os.path.join(here, "Suno prompt writer.html"), "w", encoding="utf-8", newline="\n") as f:
        f.write(page())
