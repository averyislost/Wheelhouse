CREATE TABLE base_location (id INTEGER NOT NULL PRIMARY KEY, path TEXT);
CREATE TABLE location (item_pid INTEGER NOT NULL, sub_id INTEGER NOT NULL DEFAULT 0,
 base_location_id INTEGER DEFAULT 0, location_type INTEGER, location TEXT,
 extension INTEGER, kind_id INTEGER DEFAULT 0, date_created INTEGER DEFAULT 0,
 file_size INTEGER DEFAULT 0, file_creator INTEGER, file_type INTEGER,
 num_dir_levels_file INTEGER, num_dir_levels_lib INTEGER,
 PRIMARY KEY (item_pid, sub_id));
