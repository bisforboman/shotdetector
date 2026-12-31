### Fixed

- `shotdetect diff`: a shot that fades in from black or out to black could be reported a few frames off (trims such as
  −3 and 3 where it had none). Nearly flat pictures, whose only detail is the encoder's noise, now count less when a
  shot's frames are lined up.
